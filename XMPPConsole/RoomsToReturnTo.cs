/*
 * Copyright (c) 2010-2027 GraphDefined GmbH <achim.friedland@graphdefined.com>
 * This file is part of XMPPConsole <https://www.github.com/Vanaheimr/XMPPConsole>
 *
 * Licensed under the Apache License, Version 2.0 (the "License");
 * you may not use this file except in compliance with the License.
 * You may obtain a copy of the License at
 *
 *     http://www.apache.org/licenses/LICENSE-2.0
 *
 * Unless required by applicable law or agreed to in writing, software
 * distributed under the License is distributed on an "AS IS" BASIS,
 * WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
 * See the License for the specific language governing permissions and
 * limitations under the License.
 */

#region Usings

using org.GraphDefined.Vanaheimr.Ratatoskr;

#endregion

namespace org.GraphDefined.Vanaheimr.XMPPConsole
{

    /// <summary>
    /// The rooms somebody entered and did not leave - so that after an outage the
    /// console goes back into them.
    /// </summary>
    /// <param name="Enter">Tries once to get into a room.</param>
    /// <param name="IsInside">Whether we are in that room as things stand.</param>
    /// <param name="Report">What is to be said about a room that does not let us in.</param>
    /// <param name="Delays">How long to wait after the first attempt, after the second, and so on.</param>
    /// <remarks>
    /// A new stream begins outside of every room, and no room says so. The
    /// console was online again, and nothing ever came out of the rooms it was
    /// left running for.
    ///
    /// <b>Not letting us in is ordinary</b>, right after an outage: the room
    /// service of a server may come up later than the server, and a server that
    /// has not noticed the outage still has us standing in the room, under the
    /// very name we ask for. It keeps such a session for five or ten minutes, so
    /// it is asked again for a little longer than that.
    ///
    /// Only one attempt per room at a time: the client files both under the
    /// address of the room, and the first one to be given up would take the
    /// second with it.
    /// </remarks>
    public sealed class RoomsToReturnTo(Func<RoomsToReturnTo.Visit, CancellationToken, Task<RoomsToReturnTo.Answer>>  Enter,
                                        Func<JID, Boolean>                                                            IsInside,
                                        Action<JID, String>                                                           Report,
                                        IReadOnlyList<TimeSpan>?                                                      Delays = null)
    {

        #region Data

        /// <summary>
        /// A room we were in.
        /// </summary>
        /// <param name="Encrypted">Whether what was said there went out encrypted.</param>
        /// <param name="Since">Since when we are not in there any more.</param>
        /// <param name="PutOut">What put us out for good, as a sentence - or null when there is a way back.</param>
        /// <param name="GivenUp">Why nobody is trying to get back in any more, or null while somebody is.</param>
        public sealed record Visit(JID        Room,
                                   String     Nick,
                                   Boolean    Encrypted   = false,
                                   DateTime?  Since       = null,
                                   String?    PutOut      = null,
                                   String?    GivenUp     = null);

        /// <summary>
        /// What came of an attempt.
        /// </summary>
        /// <param name="Refusal">Why it did not work, or null when we are in.</param>
        /// <param name="IsFinal">Whether asking again would be of no use.</param>
        public readonly record struct Answer(String? Refusal, Boolean IsFinal = false);

        private readonly IReadOnlyList<TimeSpan>  delays  = Delays ??
                                                            [
                                                                TimeSpan.FromSeconds(5),
                                                                TimeSpan.FromSeconds(15),
                                                                TimeSpan.FromSeconds(30),
                                                                .. Enumerable.Repeat(TimeSpan.FromMinutes(1), 14)
                                                            ];

        private readonly Lock                                                               sync      = new();
        private readonly Dictionary<JID, Visit>                                             visits    = [];
        private readonly Dictionary<JID, (Task Task, CancellationTokenSource Cancellation)>  underWay  = [];
        private readonly Dictionary<JID, (Int32 Times, DateTime Last)>                      removals  = [];

        /// <summary>
        /// How long nothing may have happened for a removal to be the first one
        /// again. Longer than any of the delays.
        /// </summary>
        private static readonly TimeSpan  LongAgo  = TimeSpan.FromMinutes(10);

        #endregion

        #region Entered(Room, Nick, Encrypted = false) / Lost(Room, When) / PutOut(Room, What) / GiveUp(Room, Why) / Forget(Room)

        /// <summary>
        /// We are in this room, under this name.
        /// </summary>
        public void Entered(JID Room, String Nick, Boolean Encrypted = false)
        {
            lock (sync)
                visits[Room.Bare] = new Visit(Room.Bare, Nick, Encrypted);
        }

        /// <summary>
        /// We are not in there any more, and that was nobody's wish.
        /// </summary>
        /// <returns>Whether it was one of the rooms, so that nobody meant to leave it.</returns>
        public Boolean Lost(JID Room, DateTime When)
        {
            lock (sync)
            {

                if (!visits.TryGetValue(Room.Bare, out var visit))
                    return false;

                visits[Room.Bare] = visit with { Since = visit.Since ?? When };
                return true;

            }
        }

        /// <summary>
        /// We were thrown out, or the room is gone. Nobody goes back there by
        /// themselves, but it is still where the next line would go - so it is
        /// kept, until somebody enters it again or gives it up.
        /// </summary>
        /// <param name="What">What happened, as a sentence without its full stop.</param>
        /// <remarks>
        /// Of a room that was left on purpose nothing is known here any more, and
        /// nothing is noted: leaving it looks the same from the room.
        /// </remarks>
        /// <returns>Whether it was one of the rooms, so that nobody meant to leave it.</returns>
        public Boolean PutOut(JID Room, String What)
        {
            lock (sync)
            {

                if (!visits.TryGetValue(Room.Bare, out var visit))
                    return false;

                visits[Room.Bare] = visit with { PutOut = What };
                return true;

            }
        }

        /// <summary>
        /// It did not let us in, and is not asked again before the next
        /// connection. Still one of the rooms, but nothing is on its way there.
        /// </summary>
        /// <param name="Why">What it said, as it would stand behind a colon.</param>
        public void GiveUp(JID Room, String Why)
        {

            if (IsInside(Room.Bare))
                return;

            lock (sync)
                if (visits.TryGetValue(Room.Bare, out var visit))
                    visits[Room.Bare] = visit with { GivenUp = Why };

        }

        /// <summary>
        /// Left, or given up: nothing to go back to.
        /// </summary>
        /// <returns>Whether it was one of the rooms.</returns>
        public Boolean Forget(JID Room)
        {
            lock (sync)
            {
                removals.Remove(Room.Bare);
                return visits.Remove(Room.Bare);
            }
        }

        #endregion

        #region Outside / OutsideOf(Room) / IsOutside(Room)

        /// <summary>
        /// The rooms we did not leave and are not in, those we were thrown out of
        /// among them.
        /// </summary>
        public IReadOnlyList<Visit> Outside
        {
            get
            {

                Visit[] all;

                lock (sync)
                    all = [.. visits.Values];

                return [.. all.Where(visit => !IsInside(visit.Room))];

            }
        }

        /// <summary>
        /// This room, when we did not leave it and are not in it. What is said to
        /// it now, or to somebody in it, would not get there.
        /// </summary>
        public Visit? OutsideOf(JID Room)
            => Outside.FirstOrDefault(visit => visit.Room == Room.Bare);

        /// <summary>
        /// Whether we did not leave this room and are not in it.
        /// </summary>
        public Boolean IsOutside(JID Room)
            => OutsideOf(Room) is not null;

        #endregion

        #region ReturnAsync(CancellationToken) / ReturnLaterAsync(Room, When, CancellationToken)

        /// <summary>
        /// Goes back into every room we are not in and were not thrown out of.
        /// After a stream that was taken up again that is none.
        /// </summary>
        /// <param name="CancellationToken">Ends with the connection.</param>
        public Task ReturnAsync(CancellationToken CancellationToken)
            => Task.WhenAll(Outside.Where (visit => visit.PutOut is null).
                                    Select(visit => ReturnAsync(visit.Room, TimeSpan.Zero, CancellationToken)));

        /// <summary>
        /// Out of this room although the connection stands, and nobody wanted
        /// that: goes back, but not at once. It may only just have been shut down.
        /// </summary>
        /// <remarks>
        /// A room that lets us in and removes us again, over and over, is waited
        /// for longer each time and given up in the end. Without that the console
        /// would come and go there every few seconds, in front of everybody in it.
        /// </remarks>
        /// <param name="When">When we were removed.</param>
        /// <param name="CancellationToken">Ends with the connection.</param>
        public async Task ReturnLaterAsync(JID Room, DateTime When, CancellationToken CancellationToken)
        {

            Int32 times;

            lock (sync)
            {

                if (!Lost(Room, When))
                    return;

                times = removals.TryGetValue(Room.Bare, out var before) && When - before.Last < LongAgo
                            ? before.Times
                            : 0;

                removals[Room.Bare] = (times + 1, When);

            }

            if (times < delays.Count)
                await ReturnAsync(Room, delays[times], CancellationToken);

            else
            {
                await StopAsync(Room);
                NotBack(Room.Bare, "it removes this console each time");
            }

        }

        private async Task ReturnAsync(JID Room, TimeSpan Wait, CancellationToken CancellationToken)
        {

            var room = Room.Bare;

            await StopAsync(room);

            Task task;

            lock (sync)
            {

                // Somebody else was quicker.
                if (underWay.ContainsKey(room))
                    return;

                var cancellation = CancellationTokenSource.CreateLinkedTokenSource(CancellationToken);

                task            = Task.Run(() => TryAsync(room, Wait, cancellation.Token), System.Threading.CancellationToken.None);
                underWay[room]  = (task, cancellation);

            }

            await task;

        }

        private async Task TryAsync(JID Room, TimeSpan Wait, CancellationToken CancellationToken)
        {
            try
            {

                lock (sync)
                    if (visits.TryGetValue(Room, out var before))
                        visits[Room] = before with { GivenUp = null };

                await Task.Delay(Wait, CancellationToken);

                for (var attempt = 0; ; attempt++)
                {

                    if (attempt > 0)
                        await Task.Delay(delays[attempt - 1], CancellationToken);

                    Visit? visit;

                    lock (sync)
                        visit = visits.GetValueOrDefault(Room);

                    if (visit is null || visit.PutOut is not null || IsInside(Room))
                        return;

                    var answer = await Enter(visit, CancellationToken);

                    // Called off in the middle, which looks like a room that
                    // does not answer.
                    if (answer.Refusal is null || CancellationToken.IsCancellationRequested)
                        return;

                    if (answer.IsFinal || attempt >= delays.Count)
                    {
                        NotBack(Room, answer.Refusal);
                        return;
                    }

                    if (attempt == 0)
                        Report(Room, $"Not back in {Room} yet: {answer.Refusal}. Trying on.");

                }

            }
            catch (OperationCanceledException)
            { }

            // The connection is gone once more, and the next one begins here
            // again. Anything else is worth a line.
            catch (Exception e)
            {
                if (!CancellationToken.IsCancellationRequested)
                    NotBack(Room, e.Message.TrimEnd('.'));
            }
        }

        /// <summary>
        /// Noted before it is said: whoever reads it may type the next line at
        /// once.
        /// </summary>
        private void NotBack(JID Room, String Why)
        {
            GiveUp(Room, Why);
            Report(Room, $"Not back in {Room}: {Why}. /join {Room} tries again, /part gives it up.");
        }

        #endregion

        #region StopAsync(Room)

        /// <summary>
        /// Ends the attempts for this room, and returns when none is under way
        /// any more.
        /// </summary>
        public async Task StopAsync(JID Room)
        {

            (Task Task, CancellationTokenSource Cancellation) running;

            lock (sync)
                if (!underWay.Remove(Room.Bare, out running))
                    return;

            await running.Cancellation.CancelAsync();
            await running.Task;

            running.Cancellation.Dispose();

        }

        #endregion

    }

}
