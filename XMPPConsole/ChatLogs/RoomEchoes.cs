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

namespace org.GraphDefined.Vanaheimr.XMPPConsole.ChatLogs
{

    /// <summary>
    /// What was said in a room and has not come back from it yet.
    /// </summary>
    /// <remarks>
    /// A room hands every line to everybody, whoever wrote it included. Written
    /// down when it was sent and once more when it came back, everything said
    /// from here stood in the log twice.
    ///
    /// <b>What comes back is what counts</b>: it was said when the room says so,
    /// in the order everybody else saw it, and a line the room refused was never
    /// said at all. What never comes back is kept here, so that it can still be
    /// written down for what it is.
    ///
    /// <b>By its text and not by its id.</b> The id is known once the sending
    /// has returned, and by then the room may have answered already.
    /// </remarks>
    public sealed class RoomEchoes
    {

        #region Data

        /// <summary>
        /// A line on its way through a room.
        /// </summary>
        public sealed class Line(String Room, String Text, String? Note)
        {
            public String    Room  { get; } = Room;
            public String    Text  { get; } = Text;
            public String?   Note  { get; } = Note;
            public DateTime  When  { get; } = DateTime.Now;
        }

        private readonly Lock        sync   = new();
        private readonly List<Line>  lines  = [];

        #endregion

        #region Expect(Room, Text, Note = null)

        /// <summary>
        /// To be called <b>before</b> the line is sent.
        /// </summary>
        public Line Expect(String Room, String Text, String? Note = null)
        {

            var line = new Line(Room, Text, Note);

            lock (sync)
                lines.Add(line);

            return line;

        }

        #endregion

        #region Forget(Line)

        /// <summary>
        /// It was not sent after all, or in a way that does not come back
        /// readable.
        /// </summary>
        public void Forget(Line Line)
        {
            lock (sync)
                lines.Remove(Line);
        }

        #endregion

        #region Arrived(Room, Text)

        /// <summary>
        /// The room handed out a line under our name.
        /// </summary>
        /// <returns>
        /// Whether it was said from here. The same name may be used by another
        /// device of the same person.
        /// </returns>
        public Boolean Arrived(String Room, String Text)
        {
            lock (sync)
            {

                // The oldest, because a room keeps the order.
                var index = lines.FindIndex(line => line.Room == Room && line.Text == Text);

                if (index < 0)
                    return false;

                lines.RemoveAt(index);
                return true;

            }
        }

        #endregion

        #region TakeMissing()

        /// <summary>
        /// Everything that never came back, for the last time.
        /// </summary>
        public IReadOnlyList<Line> TakeMissing()
        {
            lock (sync)
            {
                Line[] missing = [.. lines];
                lines.Clear();
                return missing;
            }
        }

        #endregion

    }

}
