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

using org.GraphDefined.Vanaheimr.XMPPConsole.ConsoleUI;

#endregion

namespace org.GraphDefined.Vanaheimr.XMPPConsole.Tests
{

    /// <summary>
    /// The line being typed: that it is still on the screen after something
    /// else was written, and that the keys do what they do everywhere.
    /// </summary>
    [TestFixture]
    public class LineEditorTests
    {

        #region Helpers

        private static ConsoleKeyInfo Key(ConsoleKey  Key,
                                          Char        Character   = '\0',
                                          Boolean     Control     = false,
                                          Boolean     Alt         = false)

            => new (Character, Key, false, Alt, Control);

        private static void Type(LineEditor Editor, String Text)
        {
            foreach (var c in Text)
                Editor.Press(new ConsoleKeyInfo(c, ConsoleKey.None, false, false, false));
        }

        /// <summary>
        /// What a terminal shows after these writes: carriage return,
        /// backspace and line feed do what they do, everything else stands
        /// where the cursor was.
        /// </summary>
        private static (List<String> Rows, Int32 Column) Screen(String Written)
        {

            var rows    = new List<List<Char>> { new () };
            var column  = 0;

            foreach (var c in Written)
                switch (c)
                {
                    case '\r':  column = 0;                          break;
                    case '\b':  column--;                            break;
                    case '\n':  rows.Add([]);  column = 0;           break;
                    default:
                        while (rows[^1].Count <= column) rows[^1].Add(' ');
                        rows[^1][column++] = c;
                        break;
                }

            return (rows.Select(row => new String([.. row]).TrimEnd()).ToList(), column);

        }

        #endregion


        #region WhatWasTypedIsStillThere_AfterAMessage()

        /// <summary>
        /// Somebody is typing, a message comes in, and the half line stands
        /// there again - with the cursor where it was.
        /// </summary>
        /// <remarks>
        /// The one thing the shared output was made for and did not do: it drew
        /// the prompt back and not the words behind it. They were still going
        /// to be sent, and nobody could see them.
        /// </remarks>
        [Test]
        public void WhatWasTypedIsStillThere_AfterAMessage()
        {

            var written  = new StringWriter();
            var editor   = new LineEditor();
            var output   = new ConsoleOutput(() => "> ", written, () => 40, editor);

            Type(editor, "Hello wrld");
            editor.Press(Key(ConsoleKey.LeftArrow));
            editor.Press(Key(ConsoleKey.LeftArrow));
            editor.Press(Key(ConsoleKey.LeftArrow));

            output.WriteLine("Message from Bob");

            var (rows, column) = Screen(written.ToString());

            Assert.Multiple(() =>
            {
                Assert.That(rows[0],   Is.EqualTo("Message from Bob"));
                Assert.That(rows[^1],  Is.EqualTo("> Hello wrld"),
                            "What had been typed is gone from the screen.");
                Assert.That(column,    Is.EqualTo("> Hello w".Length),
                            "The cursor is not where it was.");
            });

        }

        #endregion

        #region AMessageWhileTyping_DoesNotChangeTheLine()

        /// <summary>
        /// The same through the whole loop: keys, a message in between, the
        /// line that comes out.
        /// </summary>
        [Test]
        public void AMessageWhileTyping_DoesNotChangeTheLine()
        {

            var written  = new StringWriter();
            var output   = new ConsoleOutput(() => "> ", written, () => 40, new LineEditor());
            var keys     = new Queue<ConsoleKeyInfo>("Hi Bob\r".Select(
                               c => new ConsoleKeyInfo(c, c == '\r' ? ConsoleKey.Enter : ConsoleKey.None, false, false, false)));

            var line = output.ReadLine(() =>
            {

                if (keys.Count == 4)
                    output.WriteLine("Message from Carol");

                return keys.Dequeue();

            });

            var (rows, _) = Screen(written.ToString());

            Assert.Multiple(() =>
            {
                Assert.That(line,                                 Is.EqualTo("Hi Bob"));
                Assert.That(rows.Where(row => row.Length > 0),    Is.EqualTo(new[] { "Message from Carol", "> Hi Bob" }));
            });

        }

        #endregion

        #region AltGr_IsNotAShortcut()

        /// <summary>
        /// The '@' of a German keyboard arrives as Control and Alt with Q, and
        /// 'E' with both is the euro sign.
        /// </summary>
        [Test]
        public void AltGr_IsNotAShortcut()
        {

            var editor = new LineEditor();

            Type(editor, "bob");
            editor.Press(Key(ConsoleKey.Q, '@', Control: true, Alt: true));
            editor.Press(Key(ConsoleKey.E, '€', Control: true, Alt: true));

            Assert.That(editor.Text, Is.EqualTo("bob@€"));

        }

        #endregion

        #region Editing_InTheMiddle()

        [Test]
        public void Editing_InTheMiddle()
        {

            var editor = new LineEditor();

            Type(editor, "one two three");
            editor.Press(Key(ConsoleKey.W, '\u0017', Control: true));
            Assert.That(editor.Text, Is.EqualTo("one two "));

            editor.Press(Key(ConsoleKey.Home));
            editor.Press(Key(ConsoleKey.Delete));
            Type(editor, "O");
            Assert.That(editor.Text, Is.EqualTo("One two "));

            editor.Press(Key(ConsoleKey.End));
            editor.Press(Key(ConsoleKey.Backspace, '\b'));
            Assert.That(editor.Text, Is.EqualTo("One two"));

            // At either edge nothing happens, and nothing throws.
            editor.Press(Key(ConsoleKey.Delete));
            editor.Press(Key(ConsoleKey.RightArrow));
            editor.Press(Key(ConsoleKey.Home));
            editor.Press(Key(ConsoleKey.LeftArrow));
            editor.Press(Key(ConsoleKey.Backspace, '\b'));
            Assert.That(editor.Text, Is.EqualTo("One two"));

            editor.Press(Key(ConsoleKey.Escape, '\u001B'));
            Assert.That(editor.Text, Is.Empty);

        }

        #endregion

        #region AnEmoji_IsOneCharacter()

        /// <summary>
        /// Two keys, one character - and one press of the backspace key.
        /// </summary>
        [Test]
        public void AnEmoji_IsOneCharacter()
        {

            var editor = new LineEditor();

            Type(editor, "a🌍");
            Assert.That(editor.Text, Is.EqualTo("a🌍"));

            editor.Press(Key(ConsoleKey.LeftArrow));
            Assert.That(editor.Render("> ", 40), Is.EqualTo("> a🌍\b\b"),
                        "It is two columns wide, so the cursor goes back by two.");

            editor.Press(Key(ConsoleKey.End));
            editor.Press(Key(ConsoleKey.Backspace, '\b'));
            Assert.That(editor.Text, Is.EqualTo("a"));

        }

        #endregion

        #region ALongLine_StaysInOneRow()

        /// <summary>
        /// Longer than the window: the part around the cursor is shown and the
        /// row is never left.
        /// </summary>
        [Test]
        public void ALongLine_StaysInOneRow()
        {

            var editor = new LineEditor();

            Type(editor, "abcdefghijklmnopqrstuvwxyz");

            var atTheEnd = editor.Render("> ", 13);
            editor.Press(Key(ConsoleKey.Home));
            var atTheStart = editor.Render("> ", 13);

            Assert.Multiple(() =>
            {
                Assert.That(atTheEnd,    Is.EqualTo("> qrstuvwxyz"));
                Assert.That(atTheStart,  Is.EqualTo("> abcdefghij" + new String('\b', 10)));
                Assert.That(editor.Text, Is.EqualTo("abcdefghijklmnopqrstuvwxyz"));
            });

        }

        #endregion

        #region TheArrows_BringOldLinesBack()

        [Test]
        public void TheArrows_BringOldLinesBack()
        {

            var editor = new LineEditor();

            Type(editor, "/roster");
            editor.Take();
            Type(editor, "y");
            editor.Take(Remember: false);
            Type(editor, "/who");
            editor.Take();

            Type(editor, "half a li");

            editor.Press(Key(ConsoleKey.UpArrow));
            Assert.That(editor.Text, Is.EqualTo("/who"));

            editor.Press(Key(ConsoleKey.UpArrow));
            Assert.That(editor.Text, Is.EqualTo("/roster"), "The answer to a question is no line to bring back.");

            editor.Press(Key(ConsoleKey.UpArrow));
            Assert.That(editor.Text, Is.EqualTo("/roster"));

            editor.Press(Key(ConsoleKey.DownArrow));
            editor.Press(Key(ConsoleKey.DownArrow));
            Assert.That(editor.Text, Is.EqualTo("half a li"), "The line begun was lost while looking.");

        }

        #endregion

        #region TheEndOfTheInput_OnlyOnAnEmptyLine()

        [Test]
        public void TheEndOfTheInput_OnlyOnAnEmptyLine()
        {

            var editor  = new LineEditor();
            var ctrlD   = Key(ConsoleKey.D, '\u0004', Control: true);

            Assert.That(editor.Press(ctrlD), Is.EqualTo(LineEditorResult.EndOfInput));

            Type(editor, "x");
            Assert.That(editor.Press(ctrlD), Is.EqualTo(LineEditorResult.Editing));

        }

        #endregion

    }

}
