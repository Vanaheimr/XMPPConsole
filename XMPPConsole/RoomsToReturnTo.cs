/*
 * Copyright (c) 2010-2026 GraphDefined GmbH <achim.friedland@graphdefined.com>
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
        public sealed record Visit(JID        Room,
                                   String     Nick,
                                   Boolean    Encrypted   = false,
                                   DateTime?  Since       = null);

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

        #endregion

        #region Entered(Room, Nick, Encrypted = false) / Lost(Room, When) / Forget(Room)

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
        public void Lost(JID Room, DateTime When)
        {
            lock (sync)
                if (visits.TryGetValue(Room.Bare, out var visit))
                    visits[Room.Bare] = visit with { Since = visit.Since ?? When };
        }

        /// <summary>
        /// Left, thrown out, or gone: nothing to go back to.
        /// </summary>
        /// <returns>Whether it was one of the rooms.</returns>
        public Boolean Forget(JID Room)
        {
            lock (sync)
                return visits.Remove(Room.Bare);
        }

        #endregion

        #region Outside

        /// <summary>
        /// The rooms we belong in and are not in.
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
        /// Whether we belong in this room and are not in it. What is said to it
        /// now, or to somebody in it, would not get there.
        /// </summary>
        public Boolean IsOutside(JID Room)
            => Outside.Any(visit => visit.Room == Room.Bare);

        #endregion

        #region ReturnAsync(CancellationToken) / ReturnAsync(Room, Later, CancellationToken)

        /// <summary>
        /// Goes back into every room we belong in and are not in. After a stream
        /// that was taken up again that is none.
        /// </summary>
        /// <param name="CancellationToken">Ends with the connection.</param>
        public Task ReturnAsync(CancellationToken CancellationToken)
            => Task.WhenAll(Outside.Select(visit => ReturnAsync(visit.Room, false, CancellationToken)));

        /// <summary>
        /// Goes back into this room.
        /// </summary>
        /// <param name="Later">Not at once: it has only just been shut down.</param>
        public async Task ReturnAsync(JID Room, Boolean Later, CancellationToken CancellationToken)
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

                task            = Task.Run(() => TryAsync(room, Later, cancellation.Token), System.Threading.CancellationToken.None);
                underWay[room]  = (task, cancellation);

            }

            await task;

        }

        private async Task TryAsync(JID Room, Boolean Later, CancellationToken CancellationToken)
        {
            try
            {

                for (var attempt = 0; ; attempt++)
                {

                    if (attempt > 0 || Later)
                        await Task.Delay(delays[Math.Max(attempt - 1, 0)], CancellationToken);

                    Visit? visit;

                    lock (sync)
                        visit = visits.GetValueOrDefault(Room);

                    if (visit is null || IsInside(Room))
                        return;

                    var answer = await Enter(visit, CancellationToken);

                    // Called off in the middle, which looks like a room that
                    // does not answer.
                    if (answer.Refusal is null || CancellationToken.IsCancellationRequested)
                        return;

                    if (answer.IsFinal || attempt >= delays.Count)
                    {
                        Report(Room, $"Not back in {Room}: {answer.Refusal}. /join {Room} tries again, /part gives it up.");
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
                    Report(Room, $"Not back in {Room}: {e.Message}");
            }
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
