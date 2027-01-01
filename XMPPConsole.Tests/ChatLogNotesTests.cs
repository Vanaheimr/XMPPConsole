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

using org.GraphDefined.Vanaheimr.XMPPConsole.ChatLogs;

#endregion

namespace org.GraphDefined.Vanaheimr.XMPPConsole.Tests
{

    /// <summary>
    /// What a line of the log is called.
    /// </summary>
    [TestFixture]
    public class ChatLogNotesTests
    {

        /// <summary>
        /// Both names where there are two, one where they are the same - and a
        /// line without any says so.
        /// </summary>
        [TestCase("room-7", "msg-1", "id room-7, sent as msg-1, encrypted")]
        [TestCase("msg-1",  "msg-1", "id msg-1, encrypted")]
        [TestCase("msg-1",  null,    "id msg-1, encrypted")]
        [TestCase(null,     "msg-1", "sent as msg-1, encrypted")]
        [TestCase(null,     "",      "no id, encrypted")]
        public void ALine_IsCalledByItsNames(String? Id, String? SentAs, String Note)
            => Assert.That(ChatLogNotes.Of(Id, SentAs, null, "encrypted"), Is.EqualTo(Note));

        /// <summary>
        /// An id is chosen by whoever sends it, and must not say more about the
        /// line than its name.
        /// </summary>
        [TestCase("3f2b-11:a/b@c_d=",  "3f2b-11:a/b@c_d=")]
        [TestCase("1, encrypted",      "\"1, encrypted\"")]
        [TestCase("1]  [encrypted",    "\"1]  [encrypted\"")]
        [TestCase("1\", encrypted",    "\"1\"\", encrypted\"")]
        public void AnId_SaysNothingElse(String Id, String Written)
            => Assert.That(ChatLogNotes.Quoted(Id), Is.EqualTo(Written));

    }

}
