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

using System.Text;

#endregion

namespace org.GraphDefined.Vanaheimr.XMPPConsole.ConsoleUI
{

    /// <summary>
    /// What a stranger wrote, in a form that can stand on this screen without
    /// pretending to be something else.
    /// </summary>
    /// <remarks>
    /// <b>On a console the layout is the proof.</b> That a line begins with a
    /// time and a name is all that says who wrote it - so a message containing
    /// a line break and then <c>[12:00:00] carol@example.org: …</c> was, on the
    /// screen, a message from Carol. Nothing was broken and nothing was forged
    /// on the wire; it merely looked that way to the one reading it.
    ///
    /// So nothing out of a message ever begins a line: what comes behind a line
    /// break is indented and carries a bar. Characters that would steer the
    /// terminal rather than print are replaced and not dropped, because
    /// somebody should see that there was something.
    /// </remarks>
    public static class DisplayText
    {

        /// <summary>
        /// What stands before every further line of the same message. As wide
        /// as the time of day before the first one.
        /// </summary>
        public const String Continuation = "         \u2502 ";

        private const Char Replacement = '\uFFFD';


        #region Message(Text)

        /// <summary>
        /// A message, over as many lines as it has.
        /// </summary>
        public static String Message(String? Text)
            => Clean(Text, Environment.NewLine + Continuation);

        #endregion

        #region Line   (Text)

        /// <summary>
        /// Something that is one line by its nature: a name, a reason, the
        /// subject of a room.
        /// </summary>
        public static String Line(String? Text)
            => Clean(Text, " \u21B5 ");

        #endregion


        #region (private) Clean(Text, LineBreak)

        private static String Clean(String? Text, String LineBreak)
        {

            if (String.IsNullOrEmpty(Text))
                return "";

            var builder = new StringBuilder(Text.Length + 16);

            for (var i = 0; i < Text.Length; i++)
            {

                var c = Text[i];

                switch (c)
                {

                    case '\r' when i + 1 < Text.Length && Text[i + 1] == '\n':
                        break;

                    case '\r' or '\n' or '\u0085' or '\u2028' or '\u2029':
                        builder.Append(LineBreak);
                        break;

                    case '\t':
                        builder.Append("    ");
                        break;

                    // The overrides and isolates of the bidirectional
                    // algorithm: they turn around what is read without changing
                    // what is there. The plain marks U+200E and U+200F stay,
                    // Arabic and Hebrew need them.
                    case >= '\u202A' and <= '\u202E':
                    case >= '\u2066' and <= '\u2069':
                        builder.Append(Replacement);
                        break;

                    // C1 included: XML allows it, and U+009B is to some
                    // terminals what ESC [ is to all of them.
                    default:
                        builder.Append(Char.IsControl(c) ? Replacement : c);
                        break;

                }

            }

            return builder.ToString();

        }

        #endregion

    }

}
