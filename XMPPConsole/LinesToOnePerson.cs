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

using System.Collections.Concurrent;

using org.GraphDefined.Vanaheimr.Ratatoskr;

#endregion

namespace org.GraphDefined.Vanaheimr.XMPPConsole
{

    /// <summary>
    /// What became of a line to one person.
    /// </summary>
    /// <param name="MessageId">The id it went out under, or null when it did not go.</param>
    /// <param name="Encrypted">Whether it went out encrypted.</param>
    /// <param name="InTheClear">Why it went in the clear although OMEMO is on, or null.</param>
    /// <param name="NotSent">Why it did not go out at all, or null when it did.</param>
    /// <param name="Skipped">The devices that cannot read it.</param>
    public sealed record LineToOnePerson(String?                            MessageId,
                                         Boolean                            Encrypted,
                                         String?                            InTheClear,
                                         String?                            NotSent,
                                         IReadOnlyList<OmemoSkippedDevice>  Skipped);


    /// <summary>
    /// XEP-0384: whether a line to one person goes out encrypted, in the clear, or
    /// not at all.
    /// </summary>
    /// <param name="HadOmemo">
    /// Whether a device of this person is on file, from a line that went or came
    /// before.
    /// </param>
    /// <remarks>
    /// With OMEMO on, a typed line used to go to a person in the clear, and nothing
    /// said so - while the same line in a room carried a lock.
    ///
    /// <b>In the clear only on an answer, and never on the lack of one.</b> Whose
    /// server says that there is no OMEMO device is written to in the clear, or
    /// nobody without OMEMO could be written to any more. No answer, a changed key
    /// and a refused device are something else: whoever can hold up a stanza would
    /// decide that the next line is readable.
    ///
    /// The same goes for somebody who had a device before and is now said to have
    /// none. It is the server that says so, and the server is whom OMEMO is to keep
    /// out. Who really gave it up is written to after <see cref="LetGoInTheClear"/>.
    /// </remarks>
    public sealed class LinesToOnePerson(Func<JID, Boolean> HadOmemo)
    {

        #region Data

        private readonly ConcurrentDictionary<JID, Boolean> inTheClear = [];

        #endregion

        #region LetGoInTheClear(Person)

        /// <summary>
        /// Lines to this person go in the clear from now on, until the end of the
        /// session.
        /// </summary>
        public void LetGoInTheClear(JID Person)
            => inTheClear[Person.Bare] = true;

        #endregion

        #region EncryptAgain   (Person)

        /// <summary>
        /// Takes <see cref="LetGoInTheClear"/> back.
        /// </summary>
        public void EncryptAgain(JID Person)
            => inTheClear.TryRemove(Person.Bare, out _);

        #endregion

        #region SayAsync       (To, Encrypted, InTheClear, CannotBe = null, OrNotAtAll = false)

        /// <summary>
        /// Says it encrypted, where that is possible.
        /// </summary>
        /// <param name="To">Who it is said to.</param>
        /// <param name="Encrypted">Sends it encrypted.</param>
        /// <param name="InTheClear">Sends it in the clear.</param>
        /// <param name="CannotBe">Why nothing can be encrypted to this address at all, or null.</param>
        /// <param name="OrNotAtAll">
        /// Whether it may not go in the clear whatever the reason - an answer to an
        /// encrypted line quotes that line.
        /// </param>
        public async Task<LineToOnePerson> SayAsync(JID                    To,
                                                    Func<Task<OmemoSent>>  Encrypted,
                                                    Func<Task<String?>>    InTheClear,
                                                    String?                CannotBe    = null,
                                                    Boolean                OrNotAtAll  = false)
        {

            var why = CannotBe ?? (inTheClear.ContainsKey(To.Bare)
                                       ? "as asked for with /omemo off"
                                       : null);

            if (why is not null && !OrNotAtAll)
                return new (await InTheClear(), false, why, null, []);

            var sent = await Encrypted();

            if (sent.Readable)
                return new (sent.MessageId, true, null, null, sent.Skipped);

            if (!sent.NoOmemoThere)
                return new (null, false, null, $"no device of {To.Bare} could be given a key.", sent.Skipped);

            if (OrNotAtAll)
                return new (null, false, null, NoDeviceOf(To), sent.Skipped);

            if (HadOmemo(To.Bare))
                return new (null, false, null, $"{To.Bare} had OMEMO before, and now the server says there is none.", sent.Skipped);

            return new (await InTheClear(), false, "no OMEMO device there this client can write to", null, []);

        }

        #endregion

        #region (static) NoDeviceOf(Person)

        /// <summary>
        /// Said of somebody whose server answered that there is no device.
        /// </summary>
        public static String NoDeviceOf(JID Person)
            => $"{Person.Bare} publishes no OMEMO device this client can write to - " +
                "none at all, or only the older OMEMO.";

        #endregion

    }

}
