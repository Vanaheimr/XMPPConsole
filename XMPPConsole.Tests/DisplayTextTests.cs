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

using org.GraphDefined.Vanaheimr.XMPPConsole.ConsoleUI;

#endregion

namespace org.GraphDefined.Vanaheimr.XMPPConsole.Tests
{

    /// <summary>
    /// What a stranger wrote may not look like something somebody else wrote.
    /// </summary>
    [TestFixture]
    public class DisplayTextTests
    {

        #region ALineOfAMessage_NeverBeginsALine(LineBreak)

        /// <summary>
        /// Every character some terminal takes for the end of a line.
        /// </summary>
        [TestCase("\n")]
        [TestCase("\r")]
        [TestCase("\r\n")]
        [TestCase("\u0085")]
        [TestCase("\u2028")]
        [TestCase("\u2029")]
        public void ALineOfAMessage_NeverBeginsALine(String LineBreak)
        {

            var forged = $"hi{LineBreak}[12:00:00] carol@example.org: send it now";

            Assert.Multiple(() =>
            {

                Assert.That(DisplayText.Message(forged),
                            Is.EqualTo("hi" + Environment.NewLine + DisplayText.Continuation +
                                       "[12:00:00] carol@example.org: send it now"));

                Assert.That(DisplayText.Line(forged),
                            Is.EqualTo("hi ↵ [12:00:00] carol@example.org: send it now"));

            });

        }

        #endregion

        #region WhatSteersATerminal_IsReplaced(Character)

        /// <summary>
        /// ESC and the one-character CSI, bell, backspace, and the overrides
        /// that turn the reading direction around.
        /// </summary>
        [TestCase('\u001B')]
        [TestCase('\u009B')]
        [TestCase('\u0007')]
        [TestCase('\b')]
        [TestCase('\u202E')]
        [TestCase('\u2066')]
        public void WhatSteersATerminal_IsReplaced(Char Character)

            => Assert.That(DisplayText.Message($"a{Character}b"), Is.EqualTo("a\uFFFDb"));

        #endregion

        #region OrdinaryText_StaysAsItIs(Text)

        [TestCase("Grüße, Привет, שלום, 你好")]
        [TestCase("👨‍👩‍👧 and a 🌍")]
        [TestCase("a\u200Fb")]
        [TestCase("")]
        public void OrdinaryText_StaysAsItIs(String Text)
        {
            Assert.That(DisplayText.Message(Text),  Is.EqualTo(Text));
            Assert.That(DisplayText.Line   (Text),  Is.EqualTo(Text));
        }

        #endregion

    }

}
