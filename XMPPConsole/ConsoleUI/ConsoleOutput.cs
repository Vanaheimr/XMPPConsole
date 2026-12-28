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

namespace org.GraphDefined.Vanaheimr.XMPPConsole.ConsoleUI
{

    /// <summary>
    /// The one place everything goes to the console through: incoming
    /// messages, system notices and the log output.
    /// </summary>
    /// <remarks>
    /// A console that keeps an input line at the same time has a problem a
    /// pure output does not: <b>the user is typing right now.</b> Whoever
    /// writes in between takes their half-finished line apart and leaves them
    /// without a prompt.
    ///
    /// The event handling has taken that into account from the start and
    /// bracketed every output by hand in "erase the line ... write the prompt
    /// again" - eleven times the same two lines. <b>The logger did not take it
    /// into account</b>, for it knew nothing of all this: an
    /// <c>AddSimpleConsole</c> writes whenever it suits it.
    ///
    /// Here both run together, and under <b>one lock</b>. That is the second,
    /// less visible part: the events come from the receiving thread, the log
    /// from any thread at all, and two simultaneous outputs otherwise
    /// interleave in the middle of a word - together with the colour the one
    /// set and the other put back.
    ///
    /// <b>Why no <c>TextWriter</c> as the abstraction?</b> Because erasing the
    /// line and setting the colour are no writing operations but control. A
    /// writer that knows neither could not do the job; one that knows them
    /// would be this class again.
    /// </remarks>
    public sealed class ConsoleOutput
    {

        #region Data

        /// <summary>
        /// The writer itself, and not an object of our own.
        /// </summary>
        /// <remarks>
        /// <c>Console.Out</c> is a synchronised writer and locks on itself, so
        /// this makes a bare <c>Console.WriteLine</c> wait as well - and the
        /// answers to typed commands are several hundred of those. With a lock
        /// of our own they went into the middle of a message being drawn.
        /// </remarks>
        private readonly Object _lock;
        private readonly TextWriter _writer;
        private readonly Func<String> _prompt;
        private readonly Func<Int32> _width;
        private readonly LineEditor? _editor;

        #endregion

        #region Constructor(s)

        /// <summary>
        /// Creates the output.
        /// </summary>
        /// <param name="prompt">
        /// Delivers the prompt as it is to stand again after an output. A
        /// function and not a string: it changes with the conversation
        /// partner.
        /// </param>
        /// <param name="writer">Where it is written to; without a value the console.</param>
        /// <param name="width">
        /// How wide the line is to be erased. Without a value the console
        /// width - and if there is none (redirected output), zero: then there
        /// is nothing to erase either, because nobody is typing there.
        /// </param>
        /// <param name="editor">
        /// The line being typed, which is drawn behind the prompt every time.
        /// Without one only the prompt comes back, and what had been typed is
        /// invisible until it is sent.
        /// </param>
        public ConsoleOutput(Func<String>   prompt,
                             TextWriter?    writer  = null,
                             Func<Int32>?   width   = null,
                             LineEditor?    editor  = null)
        {

            _prompt  = prompt;
            _writer  = writer ?? Console.Out;
            _lock    = _writer;
            _width   = width  ?? ConsoleWidth;
            _editor  = editor;

        }

        #endregion


        #region Write(output)

        /// <summary>
        /// Writes something that comes <b>unasked</b>: the line begun gives
        /// way, the output appears, the prompt stands there again.
        /// </summary>
        /// <param name="output">
        /// What is to be written. As a callback and not as a string, so that
        /// multi-line and coloured outputs run as <b>one</b> operation under
        /// the lock. An output that changes the colour halfway would otherwise
        /// be interruptible at exactly that point.
        /// </param>
        public void Write(Action<TextWriter> output)
        {

            using var scope = Begin();

            output(_writer);

        }

        /// <summary>
        /// Short form for a single line without colour.
        /// </summary>
        public void WriteLine(String line)
            => Write(w => w.WriteLine(line));

        #endregion

        #region Begin()

        /// <summary>
        /// Opens an output scope: the input line gives way, and on leaving,
        /// the prompt stands there again.
        /// </summary>
        /// <remarks>
        /// For outputs that cannot be put into a callback without becoming
        /// unreadable - one that changes the colour in the middle of a
        /// <c>switch</c>, say. The scope holds the lock until it is left; for
        /// that long the console belongs to the caller alone.
        ///
        /// <b>Do not nest:</b> the lock is reentrant, but the inner scope
        /// would already write the prompt on leaving, and the outer one would
        /// put its output behind it.
        ///
        /// <b>Never across an <c>await</c>:</b> the lock belongs to a thread,
        /// and what continues afterwards is usually another one. It cannot
        /// leave the scope, and nothing is ever written again. That is why the
        /// scope is a <c>ref struct</c> - the compiler refuses it.
        /// </remarks>
        public Scope Begin()
        {

            Monitor.Enter(_lock);

            try
            {
                EraseLine();
            }
            catch
            {
                Monitor.Exit(_lock);
                throw;
            }

            return new Scope(this);

        }

        /// <summary>
        /// The end of an output scope. One without an output does nothing.
        /// </summary>
        public readonly ref struct Scope : IDisposable
        {

            private readonly ConsoleOutput? _output;

            internal Scope(ConsoleOutput output)
            {
                _output = output;
            }

            public void Dispose()
            {

                if (_output is null)
                    return;

                try
                {
                    _output._writer.Write(_output.InputLine());
                    _output._writer.Flush();
                }
                finally
                {
                    Monitor.Exit(_output._lock);
                }

            }

        }

        #endregion

        #region WritePrompt()

        /// <summary>
        /// Writes the prompt - for the caller who is expecting an input right
        /// now.
        /// </summary>
        public void WritePrompt()
        {
            lock (_lock)
            {
                _writer.Write(InputLine());
                _writer.Flush();
            }
        }

        #endregion

        #region ReadLine(readKey, remember = true)

        /// <summary>
        /// Lets somebody type a line, while everything else goes on being
        /// written above it.
        /// </summary>
        /// <param name="readKey">
        /// Waits for the next key. Called outside the lock - this is the one
        /// wait in here that lasts as long as a person takes.
        /// </param>
        /// <param name="remember">Whether the arrow keys bring the line back.</param>
        /// <param name="moreKeys">
        /// Whether a further key is waiting already. Then drawing is left to
        /// that one - nobody types that fast, so it is something pasted, and
        /// drawn key by key a long text would take seconds to arrive.
        /// </param>
        /// <returns>The line, or null when there will be no further one.</returns>
        public String? ReadLine(Func<ConsoleKeyInfo>  readKey,
                                Boolean               remember   = true,
                                Func<Boolean>?        moreKeys   = null)
        {

            var editor = _editor
                             ?? throw new InvalidOperationException("This output has no line to type into.");

            // Not merely the prompt: a command may have written past it.
            lock (_lock)
                Redraw();

            while (true)
            {

                var key     = readKey();
                var hurry   = moreKeys?.Invoke() ?? false;

                lock (_lock)
                {

                    var result = editor.Press(key);

                    if (result == LineEditorResult.Editing)
                    {

                        if (!hurry)
                            Redraw();

                        continue;

                    }

                    // To the end of it, so that what follows starts below a
                    // line which reads the way it was typed.
                    EraseLine();

                    var line = editor.Take(remember);

                    _writer.WriteLine(_prompt() + line);
                    _writer.Flush();

                    return result == LineEditorResult.EndOfInput
                               ? null
                               : line;

                }

            }

        }

        #endregion

        #region (private) Helpers

        /// <summary>
        /// The line as it is to stand there: the prompt, and what has been
        /// typed behind it.
        /// </summary>
        private String InputLine()
            => _editor is null
                   ? _prompt()
                   : _editor.Render(_prompt(), _width());

        /// <summary>
        /// Draws the line anew after a key.
        /// </summary>
        /// <remarks>
        /// In one write, because the console's writer hands every one of them
        /// to the terminal at once: in pieces the line would be seen empty for
        /// a moment on every key, and a pasted text would crawl.
        /// </remarks>
        private void Redraw()
        {
            _writer.Write(Erasure(_width()) + InputLine());
            _writer.Flush();
        }

        private static String Erasure(Int32 width)
            => width <= 0
                   ? ""
                   : "\r" + new String(' ', width - 1) + "\r";

        private void EraseLine()
        {

            var width = _width();

            if (width <= 0)
                return;

            _writer.Write(Erasure(width));

        }

        /// <summary>
        /// The console width, or 0 if there is none.
        /// </summary>
        /// <remarks>
        /// <c>Console.WindowWidth</c> throws as soon as the output is
        /// redirected - and precisely then there is no input line to be saved
        /// either. The old version caught the throw and wrote a blank line
        /// instead; that helped nobody and tore every output from the next.
        /// </remarks>
        private static Int32 ConsoleWidth()
        {
            try
            {
                return Console.WindowWidth;
            }
            catch
            {
                return 0;
            }
        }

        #endregion

    }

}
