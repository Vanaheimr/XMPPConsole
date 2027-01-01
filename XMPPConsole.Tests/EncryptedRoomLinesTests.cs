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

using NUnit.Framework;

#endregion

namespace org.GraphDefined.Vanaheimr.XMPPConsole.Tests
{

    /// <summary>
    /// A retraction coming back out of a room is not a line - whichever comes
    /// first, the room's answer or the end of the sending.
    /// </summary>
    [TestFixture]
    [FixtureLifeCycle(LifeCycle.InstancePerTestCase)]
    public class EncryptedRoomLinesTests
    {

        private const String Room = "chat@conference.localhost";

        private readonly List<String>        lines = [];
        private readonly EncryptedRoomLines  room;

        public EncryptedRoomLinesTests()
        {
            room = new ((_, named) => lines.Add(named));
        }


        [Test]
        public async Task ComingBackAfterwards_ItIsKnown()
        {

            room.CameBack(Room, "msg-1", "room-1");
            await room.RetractAsync(() => Task.FromResult("msg-2"), id => id);
            room.CameBack(Room, "msg-2", "room-2");
            room.CameBack(Room, "msg-3", "room-3");

            Assert.That(lines, Is.EqualTo(new[] { "room-1", "room-3" }));

        }

        /// <summary>
        /// The room answers before the sending has returned - and a line said
        /// just before the retraction comes back in the same moment.
        /// </summary>
        [Test]
        public async Task ComingBackBeforeItsIdIsKnown_ItIsKnownAllTheSame()
        {

            await room.RetractAsync(() => {
                                        room.CameBack(Room, "msg-1", "room-1");
                                        room.CameBack(Room, "msg-2", "room-2");
                                        Assert.That(lines, Is.Empty, "Decided before it could be known.");
                                        return Task.FromResult("msg-2");
                                    },
                                    id => id);

            Assert.That(lines, Is.EqualTo(new[] { "room-1" }));

        }

        /// <summary>
        /// A retraction that does not go takes nothing with it.
        /// </summary>
        [Test]
        public async Task WhatDoesNotGo_CostsNoLine()
        {

            await Assert.ThrowsAsync<IOException>(() => room.RetractAsync<String>(() => {
                                                                                room.CameBack(Room, "msg-1", "room-1");
                                                                                throw new IOException();
                                                                            },
                                                                            id => id));

            room.CameBack(Room, "msg-2", "room-2");

            Assert.That(lines, Is.EqualTo(new[] { "room-1", "room-2" }));

        }


        private readonly List<(String SentAs, String? Named)> written = [];

        private void WriteDown(String SentAs, String? Named)
            => written.Add((SentAs, Named));

        /// <summary>
        /// A line is written down under the name the room gave it, once - whether
        /// that comes after the sending has returned or before.
        /// </summary>
        [Test]
        public async Task ALine_IsWrittenDownWithItsName()
        {

            await room.SayAsync(() => Task.FromResult("msg-1"), id => id, WriteDown);
            Assert.That(written, Is.Empty, "Written down before it had a name.");
            room.CameBack(Room, "msg-1", "room-1");

            await room.SayAsync(() => {
                                    room.CameBack(Room, "msg-2", "room-2");
                                    return Task.FromResult("msg-2");
                                },
                                id => id,
                                WriteDown);

            room.WriteDownTheRest();

            Assert.Multiple(() =>
            {
                Assert.That(written,  Is.EqualTo(new (String, String?)[] { ("msg-1", "room-1"), ("msg-2", "room-2") }));
                Assert.That(lines,    Is.EqualTo(new[] { "room-1", "room-2" }));
            });

        }

        /// <summary>
        /// A room that names nothing costs no line: it is written down without a
        /// name after a while, and not again when one comes after all.
        /// </summary>
        [Test]
        public async Task WithoutAName_ItIsWrittenDownAllTheSame()
        {

            var hasty = new EncryptedRoomLines((_, named) => lines.Add(named), TimeSpan.FromMilliseconds(50));

            await hasty.SayAsync(() => Task.FromResult("msg-1"), id => id, WriteDown);

            Assert.That(() => written.Count, Is.EqualTo(1).After(10_000, 20));

            hasty.CameBack(Room, "msg-1", "room-1");
            hasty.WriteDownTheRest();

            Assert.Multiple(() =>
            {
                Assert.That(written,  Is.EqualTo(new (String, String?)[] { ("msg-1", null) }));
                Assert.That(lines,    Is.EqualTo(new[] { "room-1" }), "And it can still be taken back.");
            });

        }

        /// <summary>
        /// The end of the session waits for nothing - and what never went out is
        /// not written down at all.
        /// </summary>
        [Test]
        public async Task AtTheEnd_WhatWentOutIsWrittenDown()
        {

            await room.SayAsync(() => Task.FromResult<String?>("msg-1"), id => id, WriteDown);
            await room.SayAsync(() => Task.FromResult<String?>(null),    id => id, WriteDown);

            room.WriteDownTheRest();
            room.WriteDownTheRest();

            Assert.That(written, Is.EqualTo(new (String, String?)[] { ("msg-1", null) }));

        }

    }

}