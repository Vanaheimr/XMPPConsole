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

namespace org.GraphDefined.Vanaheimr.XMPPConsole
{

    /// <summary>
    /// Which of our own encrypted stanzas coming back out of a room are lines,
    /// and which are only the taking back of one.
    /// </summary>
    /// <param name="IsALine">
    /// Told the room and the name the room gave it, for every line - and never
    /// for a retraction.
    /// </param>
    /// <remarks>
    /// What we encrypted for a room we cannot read ourselves, so what comes
    /// back is an id and a name and nothing about what it is. Taken for a line,
    /// a retraction became the last thing said there, and the next /unsay took
    /// back the taking back.
    ///
    /// The id of a retraction is known once the sending has returned, and by
    /// then the room may have answered already. What comes back in between is
    /// therefore put aside until it is known which it was.
    /// </remarks>
    public sealed class EncryptedRoomLines(Action<String, String> IsALine)
    {

        #region Data

        private readonly Lock                                                sync         = new();
        private readonly HashSet<String>                                     retractions  = [];
        private readonly List<(String Room, String SentAs, String Named)>    putAside     = [];
        private          Int32                                               underWay;

        #endregion

        #region CameBack(Room, SentAs, Named)

        /// <summary>
        /// Something encrypted of our own came back.
        /// </summary>
        /// <param name="SentAs">The id it was sent under.</param>
        /// <param name="Named">The name the room gave it.</param>
        public void CameBack(String Room, String SentAs, String Named)
        {
            lock (sync)
            {

                if (underWay > 0)
                    putAside.Add((Room, SentAs, Named));

                else if (!retractions.Remove(SentAs))
                    IsALine(Room, Named);

            }
        }

        #endregion

        #region RetractAsync(Send, IdOf)

        /// <summary>
        /// Sends a retraction, and knows it again when it comes back.
        /// </summary>
        /// <param name="IdOf">The id it went out under, or null when it did not go.</param>
        public async Task<T> RetractAsync<T>(Func<Task<T>> Send, Func<T, String?> IdOf)
        {

            lock (sync)
                underWay++;

            String? id = null;

            try
            {
                var sent = await Send();
                id = IdOf(sent);
                return sent;
            }
            finally
            {
                lock (sync)
                {

                    if (id is not null)
                        retractions.Add(id);

                    if (--underWay == 0)
                    {

                        foreach (var (room, sentAs, named) in putAside)
                            if (!retractions.Remove(sentAs))
                                IsALine(room, named);

                        putAside.Clear();

                    }

                }
            }

        }

        #endregion

    }

}