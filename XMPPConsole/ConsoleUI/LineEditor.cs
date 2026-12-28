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

using System.Globalization;
using System.Text;

#endregion

namespace org.GraphDefined.Vanaheimr.XMPPConsole.ConsoleUI
{

    /// <summary>
    /// The line somebody is typing right now: its text, the cursor in it and
    /// the lines typed before it.
    /// </summary>
    /// <remarks>
    /// <b>It exists because the console keeps its input line to itself.</b>
    /// Under <c>Console.ReadLine</c> the half-typed text lies in a buffer of
    /// the operating system nobody can read. So an incoming message could erase
    /// the line and draw the prompt again, but not what had been typed behind
    /// it: the words were still there and would still be sent, and stood
    /// nowhere on the screen. Whoever wants to draw a line back has to be the
    /// one who holds it.
    ///
    /// <b>One row and never two.</b> A line longer than the window is shown as
    /// the part around the cursor. A wrapped line would have to be erased over
    /// as many rows as it covers, and how many that is depends on what the
    /// terminal makes of every character in it.
    ///
    /// Nothing here knows a console or takes a lock: keys go in, a string comes
    /// out. <see cref="ConsoleOutput"/> calls both under its own lock.
    /// </remarks>
    public sealed class LineEditor
    {

        #region Data

        /// <summary>
        /// How many lines are remembered for the arrow keys.
        /// </summary>
        public const Int32 MaxHistory = 200;

        private readonly StringBuilder  text      = new();
        private readonly List<String>   history   = [];

        private Int32   cursor;
        private Int32   recalled;
        private String  draft                     = "";
        private Char?   highSurrogate;

        #endregion

        #region Properties

        /// <summary>
        /// What has been typed so far.
        /// </summary>
        public String Text
            => text.ToString();

        /// <summary>
        /// Where the cursor stands, as an index into <see cref="Text"/>.
        /// </summary>
        public Int32 Cursor
            => cursor;

        #endregion


        #region Press(Key)

        /// <summary>
        /// Takes one key.
        /// </summary>
        /// <returns>What it means for whoever is waiting for the line.</returns>
        public LineEditorResult Press(ConsoleKeyInfo Key)
        {

            // Anything that prints is text, and this is asked first: on many
            // keyboards AltGr arrives as Control and Alt together, so the '@'
            // of every address typed on a German one looks like a shortcut.
            if (!Char.IsControl(Key.KeyChar) && Key.KeyChar != '\0')
            {
                Insert(Key.KeyChar);
                return LineEditorResult.Editing;
            }

            if (Key.Modifiers.HasFlag(ConsoleModifiers.Control) &&
               !Key.Modifiers.HasFlag(ConsoleModifiers.Alt))
            {
                switch (Key.Key)
                {

                    // The end of the input, as the terminal would have said it:
                    // Ctrl+D on Unix, Ctrl+Z on Windows - on an empty line only.
                    case ConsoleKey.D or ConsoleKey.Z when text.Length == 0:
                        return LineEditorResult.EndOfInput;

                    case ConsoleKey.A: cursor = 0;            return LineEditorResult.Editing;
                    case ConsoleKey.E: cursor = text.Length;  return LineEditorResult.Editing;
                    case ConsoleKey.U: Clear();               return LineEditorResult.Editing;
                    case ConsoleKey.W: DeleteWord();          return LineEditorResult.Editing;

                }
            }

            switch (Key.Key)
            {

                case ConsoleKey.Enter:
                    return LineEditorResult.Finished;

                case ConsoleKey.Backspace:
                {
                    var start = Previous(cursor);
                    text.Remove(start, cursor - start);
                    cursor = start;
                    break;
                }

                case ConsoleKey.Delete:
                    text.Remove(cursor, Next(cursor) - cursor);
                    break;

                case ConsoleKey.LeftArrow:   cursor = Previous(cursor);  break;
                case ConsoleKey.RightArrow:  cursor = Next(cursor);      break;
                case ConsoleKey.Home:        cursor = 0;                 break;
                case ConsoleKey.End:         cursor = text.Length;       break;
                case ConsoleKey.UpArrow:     Recall(recalled - 1);       break;
                case ConsoleKey.DownArrow:   Recall(recalled + 1);       break;
                case ConsoleKey.Escape:      Clear();                    break;

            }

            return LineEditorResult.Editing;

        }

        #endregion

        #region Take(Remember = true)

        /// <summary>
        /// Hands the finished line over and starts an empty one.
        /// </summary>
        /// <param name="Remember">
        /// Whether the arrow keys bring it back. An answer to a yes-or-no
        /// question is not a line anybody wants again.
        /// </param>
        public String Take(Boolean Remember = true)
        {

            var line = Text;

            if (Remember && line.Trim().Length > 0 && (history.Count == 0 || history[^1] != line))
            {

                history.Add(line);

                if (history.Count > MaxHistory)
                    history.RemoveAt(0);

            }

            Clear();
            recalled       = history.Count;
            draft          = "";
            highSurrogate  = null;

            return line;

        }

        #endregion

        #region Render(Prompt, Width)

        /// <summary>
        /// The prompt and the line behind it, with the cursor where it belongs.
        /// </summary>
        /// <param name="Prompt">What stands before the line.</param>
        /// <param name="Width">
        /// How many columns there are. One is always left free, because a
        /// terminal that is written full to the last column may already have
        /// moved on to the next row. Without a width nothing is cut.
        /// </param>
        public String Render(String Prompt, Int32 Width)
        {

            var elements   = Elements();
            var room       = Width <= 0
                                 ? Int32.MaxValue
                                 : Math.Max(1, Width - 1 - CellsOf(Prompt));

            // The part around the cursor: what stands before it as far as it
            // fits, and whatever room is left goes to what stands behind it.
            var at         = elements.TakeWhile(e => e.Start < cursor).Count();
            var from       = at;
            var to         = at;
            var used       = 0;

            while (from > 0 && used + elements[from - 1].Cells <= room)
                used += elements[--from].Cells;

            var behind     = 0;

            while (to < elements.Count && used + behind + elements[to].Cells <= room)
                behind += elements[to++].Cells;

            var builder    = new StringBuilder(Prompt);

            for (var i = from; i < to; i++)
                builder.Append(elements[i].Text);

            return builder.Append('\b', behind).ToString();

        }

        #endregion


        #region (private) Insert(Char)

        private void Insert(Char Character)
        {

            // Everything beyond the basic plane - every emoji - arrives as two
            // keys. Half of one is nothing that could be drawn.
            if (Char.IsHighSurrogate(Character))
            {
                highSurrogate = Character;
                return;
            }

            if (Char.IsLowSurrogate(Character))
            {

                if (highSurrogate is Char high)
                {
                    text.Insert(cursor, new String([ high, Character ]));
                    cursor += 2;
                }

                highSurrogate = null;
                return;

            }

            highSurrogate = null;
            text.Insert(cursor++, Character);

        }

        #endregion

        #region (private) Clear() / DeleteWord() / Recall(Index)

        private void Clear()
        {
            text.Clear();
            cursor = 0;
        }

        private void DeleteWord()
        {

            var start = cursor;

            while (start > 0 &&  Char.IsWhiteSpace(text[start - 1])) start--;
            while (start > 0 && !Char.IsWhiteSpace(text[start - 1])) start--;

            text.Remove(start, cursor - start);
            cursor = start;

        }

        private void Recall(Int32 Index)
        {

            if (Index < 0 || Index > history.Count)
                return;

            // The line begun is kept while somebody looks through the old ones
            // - it is the one line here that exists nowhere else.
            if (recalled == history.Count)
                draft = Text;

            recalled = Index;

            text.Clear();
            text.Append(Index == history.Count ? draft : history[Index]);
            cursor = text.Length;

        }

        #endregion

        #region (private) Previous(Index) / Next(Index) / Elements() / CellsOf(...)

        /// <summary>
        /// One character as a reader sees it - which may be several in memory.
        /// </summary>
        private readonly record struct Element(Int32 Start, String Text, Int32 Cells);

        private List<Element> Elements()
        {

            var line      = Text;
            var elements  = new List<Element>(line.Length);

            for (var i = 0; i < line.Length; )
            {
                var length  = StringInfo.GetNextTextElementLength(line, i);
                var element = line.Substring(i, length);
                elements.Add(new Element(i, element, CellsOfElement(element)));
                i += length;
            }

            return elements;

        }

        private Int32 Previous(Int32 Index)
            => Elements().LastOrDefault(e => e.Start < Index).Start;

        private Int32 Next(Int32 Index)
            => Index >= text.Length
                   ? text.Length
                   : Index + StringInfo.GetNextTextElementLength(Text, Index);

        private static Int32 CellsOf(String Line)
        {

            var cells = 0;

            for (var i = 0; i < Line.Length; )
            {
                var length = StringInfo.GetNextTextElementLength(Line, i);
                cells += CellsOfElement(Line.Substring(i, length));
                i     += length;
            }

            return cells;

        }

        /// <summary>
        /// How many columns a terminal gives this character: two for the wide
        /// scripts and for emoji, one for the rest.
        /// </summary>
        /// <remarks>
        /// An approximation, and there is nothing better to be had: the answer
        /// is the terminal's and no two of them agree on all of Unicode. Wrong
        /// by one it leaves the cursor a column off until the next key.
        /// </remarks>
        private static Int32 CellsOfElement(String Element)
        {

            if (!Rune.TryGetRuneAt(Element, 0, out var rune))
                return 1;

            if (Element.Contains('\uFE0F'))
                return 2;

            return rune.Value switch {
                       >= 0x1100  and <= 0x115F   => 2,   // Hangul Jamo
                       >= 0x2E80  and <= 0xA4CF   => 2,   // CJK, Kana, Yi
                       >= 0xAC00  and <= 0xD7A3   => 2,   // Hangul
                       >= 0xF900  and <= 0xFAFF   => 2,   // CJK compatibility
                       >= 0xFE30  and <= 0xFE6F   => 2,
                       >= 0xFF00  and <= 0xFF60   => 2,   // full width forms
                       >= 0xFFE0  and <= 0xFFE6   => 2,
                       >= 0x1F300 and <= 0x1FAFF  => 2,   // emoji
                       >= 0x20000 and <= 0x3FFFD  => 2,   // CJK extensions
                       _                          => 1
                   };

        }

        #endregion

    }


    /// <summary>
    /// What a key meant for the line being typed.
    /// </summary>
    public enum LineEditorResult
    {

        /// <summary>
        /// The line goes on.
        /// </summary>
        Editing,

        /// <summary>
        /// The line is finished.
        /// </summary>
        Finished,

        /// <summary>
        /// There will be no further line.
        /// </summary>
        EndOfInput

    }

}
