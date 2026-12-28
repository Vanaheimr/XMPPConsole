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

    }

}