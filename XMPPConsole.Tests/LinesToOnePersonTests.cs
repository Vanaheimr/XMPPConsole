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

#endregion

namespace org.GraphDefined.Vanaheimr.XMPPConsole.Tests
{

    /// <summary>
    /// When does a line to one person go encrypted, when in the clear, and when not
    /// at all?
    /// </summary>
    [TestFixture]
    [FixtureLifeCycle(LifeCycle.InstancePerTestCase)]
    public class LinesToOnePersonTests
    {

        #region Data

        private static readonly JID Bob      = JID.Parse("bob@localhost");
        private static readonly JID AtPhone  = JID.Parse("bob@localhost/phone");

        private static readonly OmemoSent Arrived   = new ("msg-1", [], Readable: true);
        private static readonly OmemoSent NoOmemo   = new (null, [ new (Bob, 0, "publishes no OMEMO device", NoOmemoThere: true) ], Readable: false, NoOmemoThere: true);
        private static readonly OmemoSent NoAnswer  = new (null, [ new (Bob, 0, "no answer about their devices") ],                  Readable: false);

        private readonly LinesToOnePerson  lines;
        private readonly List<String>      sent      = [];
        private          Boolean           hadOmemo;

        public LinesToOnePersonTests()
        {
            lines = new (_ => hadOmemo);
        }

        private Task<LineToOnePerson> SayAsync(OmemoSent  Answer,
                                               JID?       To          = null,
                                               String?    CannotBe    = null,
                                               Boolean    OrNotAtAll  = false)

            => lines.SayAsync(To ?? Bob,
                              () => { if (Answer.Readable) sent.Add("encrypted"); return Task.FromResult(Answer); },
                              () => { sent.Add("in the clear"); return Task.FromResult<String?>("msg-2"); },
                              CannotBe,
                              OrNotAtAll);

        #endregion

        [Test]
        public async Task WhoHasOmemo_IsWrittenToEncrypted()
        {

            var line = await SayAsync(Arrived);

            Assert.That(sent,             Is.EqualTo(new[] { "encrypted" }));
            Assert.That(line.MessageId,   Is.EqualTo("msg-1"));
            Assert.That(line.Encrypted,   Is.True);
            Assert.That(line.InTheClear,  Is.Null);
            Assert.That(line.NotSent,     Is.Null);

        }

        [Test]
        public async Task WhoHasNone_IsWrittenToInTheClear_AndThatIsSaid()
        {

            var line = await SayAsync(NoOmemo);

            Assert.That(sent,             Is.EqualTo(new[] { "in the clear" }));
            Assert.That(line.MessageId,   Is.EqualTo("msg-2"));
            Assert.That(line.Encrypted,   Is.False);
            Assert.That(line.InTheClear,  Does.StartWith("no OMEMO device there"));

        }

        /// <summary>
        /// Nobody answered. Whoever held the answer up would otherwise have made
        /// the line readable.
        /// </summary>
        [Test]
        public async Task NoAnswer_IsNoLeaveToWriteInTheClear()
        {

            var line = await SayAsync(NoAnswer);

            Assert.That(sent,             Is.Empty);
            Assert.That(line.MessageId,   Is.Null);
            Assert.That(line.NotSent,     Is.EqualTo("no device of bob@localhost could be given a key."));
            Assert.That(line.Skipped,     Has.Count.EqualTo(1));

        }

        /// <summary>
        /// The server says there is no device, and we have seen one.
        /// </summary>
        [Test]
        public async Task ADeviceThatIsGoneAllOfASudden_IsNoLeaveEither()
        {

            hadOmemo = true;

            var line = await SayAsync(NoOmemo);

            Assert.That(sent,          Is.Empty);
            Assert.That(line.NotSent,  Does.StartWith("bob@localhost had OMEMO before"));

        }

        /// <summary>
        /// Asked for, it goes in the clear to that person at every device of
        /// theirs, to nobody else, and only until it is taken back.
        /// </summary>
        [Test]
        public async Task AskedFor_ItGoesInTheClear()
        {

            lines.LetGoInTheClear(AtPhone);

            Assert.That((await SayAsync(Arrived)).                                         InTheClear, Does.Contain("/omemo off"));
            Assert.That((await SayAsync(Arrived, AtPhone)).                                InTheClear, Does.Contain("/omemo off"));
            Assert.That((await SayAsync(Arrived, JID.Parse("carol@localhost"))).           Encrypted,  Is.True);

            lines.EncryptAgain(Bob);

            Assert.That((await SayAsync(Arrived, AtPhone)).                                Encrypted,  Is.True);
            Assert.That(sent, Is.EqualTo(new[] { "in the clear", "in the clear", "encrypted", "encrypted" }));

        }

        /// <summary>
        /// Encrypted or not at all, whatever was asked for and whatever the server
        /// says.
        /// </summary>
        [Test]
        public async Task OrNotAtAll_NeverGoesInTheClear()
        {

            Assert.That((await SayAsync(NoOmemo,   OrNotAtAll: true)).NotSent,    Does.StartWith("bob@localhost publishes no OMEMO device"));
            Assert.That((await SayAsync(NoAnswer,  OrNotAtAll: true)).NotSent,    Is.Not.Null);
            Assert.That(sent, Is.Empty);

            lines.LetGoInTheClear(Bob);

            Assert.That((await SayAsync(NoOmemo,   OrNotAtAll: true)).NotSent,    Is.Not.Null);
            Assert.That((await SayAsync(Arrived,   OrNotAtAll: true)).Encrypted,  Is.True);
            Assert.That(sent, Is.EqualTo(new[] { "encrypted" }));

        }

        /// <summary>
        /// Where nothing can be encrypted at all, nobody is asked about devices.
        /// </summary>
        [Test]
        public async Task WhereNothingCanBeEncrypted_ItIsNotTried()
        {

            var line = await SayAsync(Arrived, CannotBe: "one occupant");

            Assert.That(sent,             Is.EqualTo(new[] { "in the clear" }));
            Assert.That(line.InTheClear,  Is.EqualTo("one occupant"));

        }

    }

}
