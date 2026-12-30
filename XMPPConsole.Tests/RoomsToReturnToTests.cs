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

using System.Collections.Concurrent;

using NUnit.Framework;

using org.GraphDefined.Vanaheimr.Ratatoskr;

using org.GraphDefined.Vanaheimr.XMPPConsole.ChatLogs;

#endregion

namespace org.GraphDefined.Vanaheimr.XMPPConsole.Tests
{

    /// <summary>
    /// Going back into the rooms after an outage, and what a room repeats then.
    /// </summary>
    [TestFixture]
    [FixtureLifeCycle(LifeCycle.InstancePerTestCase)]
    public class RoomsToReturnToTests
    {

        #region (private) Rooms

        private static readonly JID  Chat   = JID.Parse("chat@conference.localhost");
        private static readonly JID  Other  = JID.Parse("other@conference.localhost");

        private readonly ConcurrentDictionary<JID, Boolean>          inside    = [];
        private readonly ConcurrentQueue<RoomsToReturnTo.Visit>      attempts  = [];
        private readonly ConcurrentQueue<String>                     reports   = [];

        private const String TakesTheName = "the name is taken";

        /// <param name="Refusals">What the rooms answer, one after the other, before they let us in.</param>
        private RoomsToReturnTo Rooms(params RoomsToReturnTo.Answer[] Refusals)
        {

            var refusals = new ConcurrentQueue<RoomsToReturnTo.Answer>(Refusals);

            return new ((visit, _) => {

                            attempts.Enqueue(visit);

                            if (refusals.TryDequeue(out var refusal))
                                return Task.FromResult(refusal);

                            inside[visit.Room] = true;
                            return Task.FromResult(new RoomsToReturnTo.Answer(null));

                        },
                        inside.ContainsKey,
                        (_, what) => reports.Enqueue(what),
                        [.. Enumerable.Repeat(TimeSpan.FromMilliseconds(10), 3)]);

        }

        #endregion


        #region ItGoesBack_WhereItWasAndIsNot()

        /// <summary>
        /// Into every room that was not left, under the name it had there - and
        /// not into one it is still in, nor into one it left.
        /// </summary>
        [Test]
        public async Task ItGoesBack_WhereItWasAndIsNot()
        {

            var rooms = Rooms();
            var third = JID.Parse("third@conference.localhost");

            rooms.Entered(Chat,  "alice");
            rooms.Entered(Chat,  "alicia", Encrypted: true);
            rooms.Entered(Other, "alice");
            rooms.Entered(third, "alice");

            inside[Other] = true;
            Assert.That(rooms.Forget(third), Is.True);

            var when = new DateTime(2026, 12, 29, 3, 15, 0);
            rooms.Lost(Chat, when);
            rooms.Lost(Chat, when.AddHours(1));

            Assert.That(rooms.IsOutside(JID.Parse("chat@conference.localhost/bob")), Is.True);
            Assert.That(rooms.IsOutside(Other),                                      Is.False);
            Assert.That(rooms.IsOutside(third),                                      Is.False);

            await rooms.ReturnAsync(CancellationToken.None);

            Assert.That(attempts,                Is.EqualTo(new[] { new RoomsToReturnTo.Visit(Chat, "alicia", true, when) }));
            Assert.That(rooms.IsOutside(Chat),   Is.False);
            Assert.That(reports,                 Is.Empty);

        }

        #endregion

        #region ARoomThatDoesNotLetUsInYet_IsAskedAgain()

        /// <summary>
        /// Refused for now is said once, and asked again until it works.
        /// </summary>
        [Test]
        public async Task ARoomThatDoesNotLetUsInYet_IsAskedAgain()
        {

            var rooms = Rooms(new (TakesTheName), new ("it does not answer"), new (TakesTheName));

            rooms.Entered(Chat, "alice");
            await rooms.ReturnAsync(CancellationToken.None);

            Assert.That(attempts,  Has.Count.EqualTo(4));
            Assert.That(inside,    Contains.Key(Chat));
            Assert.That(reports,   Is.EqualTo(new[] { $"Not back in {Chat} yet: {TakesTheName}. Trying on." }));

        }

        #endregion

        #region ARoomThatWillNotLetUsIn_IsLeftAtThat(...)

        /// <summary>
        /// A ban is not asked twice, and a name that stays taken not for ever.
        /// Either way the console still knows that it is outside.
        /// </summary>
        [TestCase(true,  1)]
        [TestCase(false, 4)]
        public async Task ARoomThatWillNotLetUsIn_IsLeftAtThat(Boolean IsFinal, Int32 Attempts)
        {

            var rooms = Rooms([.. Enumerable.Repeat(new RoomsToReturnTo.Answer("no", IsFinal), 10)]);

            rooms.Entered(Chat, "alice");
            await rooms.ReturnAsync(CancellationToken.None);

            Assert.That(attempts,               Has.Count.EqualTo(Attempts));
            Assert.That(reports.Last(),         Is.EqualTo($"Not back in {Chat}: no. /join {Chat} tries again, /part gives it up."));
            Assert.That(rooms.IsOutside(Chat),  Is.True);

            // Nobody is on the way there any more, until the next connection.
            Assert.That(rooms.OutsideOf(Chat)?.GivenUp,  Is.EqualTo("no"));

            rooms.Entered(Chat, "alice");
            Assert.That(rooms.OutsideOf(Chat)?.GivenUp,  Is.Null);

        }

        #endregion

        #region ARoomThatRemovesUsEachTime_IsGivenUp()

        /// <summary>
        /// Removed without anybody wanting it, the console goes back - but not
        /// for ever into a room that lets it in and removes it again.
        /// </summary>
        [Test]
        public async Task ARoomThatRemovesUsEachTime_IsGivenUp()
        {

            var rooms = Rooms();
            var when  = new DateTime(2026, 12, 30, 3, 15, 0);

            async Task Removed(DateTime When)
            {
                rooms. Entered(Chat, "alice");
                inside.TryRemove(Chat, out _);
                await rooms.ReturnLaterAsync(Chat, When, CancellationToken.None);
            }

            for (var i = 0; i < 4; i++)
                await Removed(when.AddMinutes(i));

            Assert.That(attempts,                        Has.Count.EqualTo(3));
            Assert.That(rooms.OutsideOf(Chat)?.GivenUp,  Is.EqualTo("it removes this console each time"));
            Assert.That(reports,                         Is.EqualTo(new[] { $"Not back in {Chat}: it removes this console each time. " +
                                                                            $"/join {Chat} tries again, /part gives it up." }));

            // A day later that is something new.
            await Removed(when.AddDays(1));

            Assert.That(attempts,               Has.Count.EqualTo(4));
            Assert.That(rooms.IsOutside(Chat),  Is.False);

            // One that was left is nothing to go back to.
            rooms.Forget(Chat);
            inside.TryRemove(Chat, out _);
            await rooms.ReturnLaterAsync(Chat, when.AddDays(2), CancellationToken.None);

            Assert.That(attempts,               Has.Count.EqualTo(4));

        }

        #endregion

        #region PutOut_NobodyGoesBack()

        /// <summary>
        /// Thrown out of a room, nobody goes back into it by themselves - but it
        /// is known that we are outside, until somebody enters it again. A room
        /// that was left is none of them, although it says goodbye as well.
        /// </summary>
        [Test]
        public async Task PutOut_NobodyGoesBack()
        {

            var rooms = Rooms();

            rooms.Entered(Chat,  "alice");
            rooms.Entered(Other, "alice");

            rooms.Forget(Other);

            Assert.That(rooms.PutOut(Chat,  "kicked out"),  Is.True);
            Assert.That(rooms.PutOut(Other, "left"),        Is.False);

            await rooms.ReturnAsync(CancellationToken.None);
            await rooms.ReturnLaterAsync(Chat, DateTime.Now, CancellationToken.None);

            Assert.That(attempts,                         Is.Empty);
            Assert.That(rooms.OutsideOf(Chat)?.PutOut,    Is.EqualTo("kicked out"));
            Assert.That(rooms.IsOutside(Other),           Is.False);

            // Let in again, and out once more with the connection.
            rooms.Entered(Chat, "alice");
            await rooms.ReturnAsync(CancellationToken.None);

            Assert.That(attempts,  Has.Count.EqualTo(1));

        }

        #endregion

        #region OnlyOneAttemptAtATime()

        /// <summary>
        /// Stopped means that nothing is under way any more, and the next
        /// connection ends what the one before began.
        /// </summary>
        [Test]
        public async Task OnlyOneAttemptAtATime()
        {

            var atOnce   = 0;
            var most     = 0;
            var entered  = new SemaphoreSlim(0);

            var rooms = new RoomsToReturnTo(async (_, ct) => {

                                                most = Math.Max(most, Interlocked.Increment(ref atOnce));
                                                entered.Release();

                                                // A room that does not answer, called off.
                                                try   { await Task.Delay(Timeout.Infinite, ct); }
                                                catch (OperationCanceledException) { }

                                                await Task.Delay(50, CancellationToken.None);
                                                Interlocked.Decrement(ref atOnce);
                                                return new ("it does not answer");

                                            },
                                            _         => false,
                                            (_, what) => reports.Enqueue(what));

            rooms.Entered(Chat, "alice");

            var first   = rooms.ReturnAsync(CancellationToken.None);
            Assert.That(await entered.WaitAsync(TimeSpan.FromSeconds(10)), Is.True);

            var second  = rooms.ReturnAsync(CancellationToken.None);
            Assert.That(await entered.WaitAsync(TimeSpan.FromSeconds(10)), Is.True);

            await rooms.StopAsync(Chat);

            Assert.That(atOnce,   Is.Zero);
            Assert.That(most,     Is.EqualTo(1));
            Assert.That(reports,  Is.Empty, "Called off is nothing that failed.");

            await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(10));

        }

        #endregion

        #region OnlyARepetition_IsOne(...)

        /// <summary>
        /// Out of the history, called the same, from the same and saying the same
        /// - everything else is something new.
        /// </summary>
        [TestCase("bob",   "1",  "room-1",  "hello",  true,   true)]
        [TestCase("bob",   "1",  "room-1",  "hello",  false,  false, Description = "said now")]
        [TestCase("eve",   "1",  "room-1",  "hello",  true,   false, Description = "by somebody else")]
        [TestCase("bob",   "1",  "room-2",  "hello",  true,   false, Description = "under another name of the room's")]
        [TestCase("bob",   "1",  "room-1",  "bye",    true,   false, Description = "something else")]
        public void OnlyARepetition_IsOne(String Nick, String Id, String Named, String Text, Boolean Late, Boolean Expected)
        {

            static XMPPMessage Said(String Nick, String Id, String Named, String Text, Boolean Late)
            {
                var now = DateTime.Now;
                return new (JID.Parse($"{Chat}/{Nick}"), JID.Parse("alice@localhost"), Text, Id,
                            Late ? now.AddMinutes(-5) : now,
                            MessageType.GroupChat,
                            ReceivedAt: now,
                            StanzaId:   Named);
            }

            var seen = new RoomLinesSeen(PerRoom: 2);

            Assert.That(seen.IsRepeated(Said("bob", "1", "room-1", "hello", false)), Is.False);
            Assert.That(seen.IsRepeated(Said(Nick, Id, Named, Text, Late)),          Is.EqualTo(Expected));

            // Not kept for ever.
            seen.IsRepeated(Said("bob", "8", "room-8", "eight", false));
            seen.IsRepeated(Said("bob", "9", "room-9", "nine",  false));
            Assert.That(seen.IsRepeated(Said("bob", "1", "room-1", "hello", true)),  Is.False);

        }

        #endregion

    }

}
