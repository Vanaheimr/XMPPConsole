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

namespace org.GraphDefined.Vanaheimr.XMPPConsole.ChatLogs
{

    /// <summary>
    /// What has been said in the rooms while we were there, so that it is not
    /// taken for news when a room repeats it.
    /// </summary>
    /// <remarks>
    /// A room hands its last lines to everybody who enters, and to somebody who
    /// comes back most of them are not new. Only what is called the same, comes
    /// from the same and says the same is a repetition - an id alone is chosen by
    /// whoever sends the message. And only what a room hands out late can be one:
    /// whatever is said now is said.
    /// </remarks>
    public sealed class RoomLinesSeen(Int32 PerRoom = 500)
    {

        private readonly Lock                                                          sync  = new();
        private readonly Dictionary<JID, (Queue<String> InOrder, HashSet<String> All)>  rooms = [];

        /// <summary>
        /// Remembers a line, and says whether it is one that was there before.
        /// </summary>
        public Boolean IsRepeated(XMPPMessage Message)
        {

            if (Message.Type != MessageType.GroupChat)
                return false;

            var line = String.Join('\0',
                                   Message.From,
                                   Message.StanzaId ?? Message.MessageId,
                                   Message.Body);

            lock (sync)
            {

                if (!rooms.TryGetValue(Message.From.Bare, out var seen))
                    rooms[Message.From.Bare] = seen = ([], []);

                if (!seen.All.Add(line))
                    return Message.IsDelayed;

                seen.InOrder.Enqueue(line);

                if (seen.InOrder.Count > PerRoom)
                    seen.All.Remove(seen.InOrder.Dequeue());

                return false;

            }

        }

    }

}
