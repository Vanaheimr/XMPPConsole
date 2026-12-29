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
    /// What stands in brackets behind a line of the log: what it is called, and
    /// what it is besides a message.
    /// </summary>
    /// <remarks>
    /// A correction, an answer and a retraction name the line they are about by
    /// its id - so a line without one leaves the reader with a reference to
    /// nothing.
    ///
    /// <b>A line in a room has two names.</b> Answers and retractions use the
    /// one the room gave it (XEP-0461, XEP-0424), a correction the one it was
    /// sent under (XEP-0308). The first is written as <c>id</c>, the second as
    /// <c>sent as</c> where it is a different one.
    /// </remarks>
    public static class ChatLogNotes
    {

        #region Of(Id, SentAs, Notes)

        /// <summary>
        /// The note of a line that others can refer to.
        /// </summary>
        /// <param name="Id">What an answer and a retraction call it, or null when they cannot.</param>
        /// <param name="SentAs">What a correction calls it, or null when it cannot.</param>
        /// <param name="Notes">What the line is besides; null is left out.</param>
        /// <remarks>
        /// The names come first, so that "[id X" finds the line and not what
        /// refers to it. And a line without any says that: what stands in
        /// brackets at the end is then always written by this program, and
        /// never by whoever put brackets at the end of their text.
        /// </remarks>
        public static String Of(String? Id, String? SentAs, params String?[] Notes)
        {

            var names = new List<String?>(2);

            if (!String.IsNullOrEmpty(Id))
                names.Add($"id {Quoted(Id)}");

            if (!String.IsNullOrEmpty(SentAs) && SentAs != Id)
                names.Add($"sent as {Quoted(SentAs)}");

            if (names.Count == 0)
                names.Add("no id");

            return Join([.. names, .. Notes]);

        }

        #endregion

        #region Join(Notes)

        /// <summary>
        /// The note of a line nobody refers to.
        /// </summary>
        public static String Join(params String?[] Notes)
            => String.Join(", ", Notes.Where(note => !String.IsNullOrEmpty(note)));

        #endregion

        #region Quoted(Id)

        /// <summary>
        /// An id as it may stand in a note.
        /// </summary>
        /// <remarks>
        /// Whoever sends a message chooses its id, and <c>1, encrypted</c> is
        /// one. Left as it is, it would say something about the line that is not
        /// true - so whatever could be taken for part of the note is put in
        /// quotation marks. No id anybody uses is written differently for it.
        /// </remarks>
        public static String Quoted(String? Id)

            => Id is null
                   ? ""
                   : Id.Any(character => Char.IsWhiteSpace(character) ||
                                         Char.IsControl   (character) ||
                                         character is ',' or '[' or ']' or '"')
                         ? $"\"{Id.Replace("\"", "\"\"")}\""
                         : Id;

        #endregion

    }

}
