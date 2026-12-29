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

using NUnit.Framework;

using org.GraphDefined.Vanaheimr.Ratatoskr;

using static org.GraphDefined.Vanaheimr.Ratatoskr.ConnectionState;

#endregion

namespace org.GraphDefined.Vanaheimr.XMPPConsole.Tests
{

    /// <summary>
    /// What is said about the connection while it comes and goes.
    /// </summary>
    [TestFixture]
    [FixtureLifeCycle(LifeCycle.InstancePerTestCase)]
    public class ConnectionNotesTests
    {

        #region (private) Steps

        private static readonly DateTime  Lost      = new (2026, 12, 29, 3, 15, 0);

        private readonly List<String>     onScreen  = [];
        private readonly List<String>     inTheLog  = [];
        private          ConnectionState  state     = Disconnected;

        private void Go(ConnectionNotes Notes, params ConnectionState[] Steps)
        {
            foreach (var step in Steps)
            {

                var (screen, log) = Notes.Changed(state, step, Lost);

                if (screen is not null) onScreen.Add(screen);
                if (log    is not null) inTheLog.Add(log);

                state = step;

            }
        }

        private void Fail(ConnectionNotes Notes, String Error)
        {
            if (Notes.Failed(Error) is String log)
                inTheLog.Add(log);
        }

        /// <summary>
        /// Connected, and lost again.
        /// </summary>
        private ConnectionNotes AfterALoss(Boolean KeepsTrying)
        {

            var notes = new ConnectionNotes(5, KeepsTrying);

            Go(notes, Connecting, Connected);
            Assert.That(onScreen, Is.Empty, "The first connection is no reconnect.");

            Go(notes, Disconnected);
            inTheLog.Clear();

            return notes;

        }

        private void Attempts(ConnectionNotes Notes, Int32 Count, String Error = "refused")
        {
            for (var i = 0; i < Count; i++)
            {
                Go  (Notes, Reconnecting, Connecting, Disconnected);
                Fail(Notes, Error);
            }
        }

        #endregion


        #region AShortOutage_IsSaidOnce_AndWrittenDownInFull(KeepsTrying)

        /// <summary>
        /// Lost and back is one line each on the screen, and every step in the
        /// log.
        /// </summary>
        [Test]
        public void AShortOutage_IsSaidOnce_AndWrittenDownInFull([Values] Boolean KeepsTrying)
        {

            var notes = AfterALoss(KeepsTrying);

            Attempts(notes, 2);
            Go(notes, Reconnecting, Connecting, Connected);

            Assert.Multiple(() =>
            {
                Assert.That(onScreen, Is.EqualTo(new[] { "🔄 Connection lost, trying to reconnect...",
                                                         "✅ Reconnect succeeded!" }));
                Assert.That(inTheLog, Has.Count.EqualTo(9));
                Assert.That(inTheLog[^1], Is.EqualTo("connection: Connecting -> Connected"));
            });

        }

        #endregion

        #region AfterTheLastAttempt_ItIsGivenUp()

        /// <summary>
        /// The last attempt says that it was the last, and one made by hand
        /// afterwards says when it helped.
        /// </summary>
        [Test]
        public void AfterTheLastAttempt_ItIsGivenUp()
        {

            var notes = AfterALoss(KeepsTrying: false);

            Attempts(notes, 4);
            Assert.That(onScreen, Has.Count.EqualTo(1));

            Attempts(notes, 1);
            Assert.That(onScreen[^1], Is.EqualTo("❌ Given up after 5 attempts, /reconnect tries again"));

            Go(notes, Connecting, Connected);
            Assert.That(onScreen[^1], Is.EqualTo("✅ Reconnect succeeded!"));
            Assert.That(inTheLog,     Has.Count.EqualTo(5 * 3 + 2));

        }

        #endregion

        #region ALongOutage_DoesNotFillTheLog()

        /// <summary>
        /// A night without a server is a handful of lines, and the last one says
        /// how long it was.
        /// </summary>
        [Test]
        public void ALongOutage_DoesNotFillTheLog()
        {

            var notes = AfterALoss(KeepsTrying: true);

            Attempts(notes, 1000);
            Attempts(notes, 1000, "certificate expired");
            Go(notes, Reconnecting, Connecting, Connected);

            Assert.Multiple(() =>
            {

                Assert.That(onScreen, Is.EqualTo(new[] { "🔄 Connection lost, trying to reconnect...",
                                                         "✅ Reconnect succeeded!" }));

                Assert.That(inTheLog.Skip(5 * 3),
                            Is.EqualTo(new[] { "connection: still away after 5 attempts - trying on, and noted here again when it is back",
                                               "connection: certificate expired",
                                               "connection: Connecting -> Connected, at attempt 2001, away since 2026-12-29 03:15:00" }));

            });

            // And the next one begins from the beginning.
            inTheLog.Clear();
            Go(notes, Disconnected, Reconnecting, Connecting, Connected);
            Assert.That(inTheLog, Has.Count.EqualTo(4));

        }

        #endregion

        #region CalledOff_TheLogDoesNotSayItGoesOn(...)

        /// <summary>
        /// Called off while waiting or in the middle of an attempt: the log says
        /// so, once.
        /// </summary>
        [TestCase(false, "connection: Reconnecting -> Disconnected")]
        [TestCase(true,  "connection: no longer tried for")]
        public void CalledOff_TheLogDoesNotSayItGoesOn(Boolean InAnAttempt, String Expected)
        {

            var notes = AfterALoss(KeepsTrying: true);

            Attempts(notes, 7);
            inTheLog.Clear();

            Go(notes, Reconnecting);

            if (InAnAttempt)
                Go(notes, Connecting);

            Go(notes, Disconnected);

            if (notes.CalledOff() is String log)
                inTheLog.Add(log);

            Assert.That(inTheLog,          Is.EqualTo(new[] { Expected }));
            Assert.That(notes.CalledOff(), Is.Null);

        }

        #endregion

        #region ByHand_TheAttemptsAreLimited()

        /// <summary>
        /// Somebody who asks for a connection takes the place of the trying, and
        /// is told when it is over - although it was to go on.
        /// </summary>
        [Test]
        public void ByHand_TheAttemptsAreLimited()
        {

            var notes = AfterALoss(KeepsTrying: true);

            Attempts(notes, 7);
            Go(notes, Reconnecting, Disconnected);
            inTheLog.Clear();

            Go(notes, Connecting, Disconnected);
            Attempts(notes, 5);

            Assert.Multiple(() =>
            {
                Assert.That(onScreen.Skip(1), Is.EqualTo(new[] { "🔄 No connection yet, trying again...",
                                                                 "❌ Given up after 5 attempts, /reconnect tries again" }));
                Assert.That(inTheLog,         Has.Count.EqualTo(2 + 5 * 3));
            });

        }

        #endregion

        #region WithoutAFirstConnection_NothingWasLost()

        /// <summary>
        /// What was never there is not lost, and its end is the end of the
        /// program, which speaks for itself.
        /// </summary>
        [Test]
        public void WithoutAFirstConnection_NothingWasLost()
        {

            var notes = new ConnectionNotes(5, KeepsTrying: true);

            Go(notes, Connecting, Disconnected);
            Attempts(notes, 5);

            Assert.That(onScreen, Is.EqualTo(new[] { "🔄 No connection yet, trying again..." }));

        }

        #endregion

    }

}
