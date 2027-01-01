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

namespace org.GraphDefined.Vanaheimr.XMPPConsole
{

    /// <summary>
    /// What we encrypted for a room and what comes back out of it: which of it
    /// is a line, what the room calls it, and which is only the taking back of
    /// one.
    /// </summary>
    /// <param name="IsALine">
    /// Told the room and the name the room gave it, for every line - and never
    /// for a retraction.
    /// </param>
    /// <param name="Patience">
    /// How long a line waits for its name before it is written down without.
    /// </param>
    /// <remarks>
    /// What we encrypted for a room we cannot read ourselves, so what comes
    /// back is an id and a name and nothing about what it is. Taken for a line,
    /// a retraction became the last thing said there, and the next /unsay took
    /// back the taking back.
    ///
    /// The id of something is known once the sending has returned, and by then
    /// the room may have answered already. What comes back in between is
    /// therefore put aside until it is known which it was.
    ///
    /// <b>Not every room gives names</b>, and one that gives none is never heard
    /// of here at all. Hence the patience: waiting for the end of the session
    /// would cost the log every line said there, should there be no orderly end.
    /// </remarks>
    public sealed class EncryptedRoomLines(Action<String, String>  IsALine,
                                           TimeSpan?               Patience = null)
    {

        #region Data

        private readonly TimeSpan                                            patience     = Patience ?? TimeSpan.FromSeconds(10);
        private readonly Lock                                                sync         = new();
        private readonly HashSet<String>                                     retractions  = [];
        private readonly List<(String SentAs, Action<String, String?> WriteDown)>  nameless = [];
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

                else
                    Settle(Room, SentAs, Named);

            }
        }

        #endregion

        #region SayAsync    (Send, IdOf, WriteDown)

        /// <summary>
        /// Sends a line, and has it written down once the room has named it.
        /// </summary>
        /// <param name="IdOf">The id it went out under, or null when it did not go.</param>
        /// <param name="WriteDown">
        /// Told the id it went out under and the name the room gave it - or null
        /// when none came. Called once for a line that went, and never for one
        /// that did not.
        /// </param>
        public async Task<T> SayAsync<T>(Func<Task<T>>             Send,
                                         Func<T, String?>          IdOf,
                                         Action<String, String?>   WriteDown)
        {

            String? sentAs = null;

            var sent = await SendAsync(Send, IdOf, id => {
                                 sentAs = id;
                                 nameless.Add((id, WriteDown));
                             });

            if (sentAs is not null)
                _ = GiveUpOnAsync(sentAs);

            return sent;

        }

        #endregion

        #region RetractAsync(Send, IdOf)

        /// <summary>
        /// Sends a retraction, and knows it again when it comes back.
        /// </summary>
        /// <param name="IdOf">The id it went out under, or null when it did not go.</param>
        public Task<T> RetractAsync<T>(Func<Task<T>> Send, Func<T, String?> IdOf)
            => SendAsync(Send, IdOf, id => retractions.Add(id));

        #endregion

        #region WriteDownTheRest()

        /// <summary>
        /// At the end of the session: what is still waiting for its name gets
        /// none any more.
        /// </summary>
        public void WriteDownTheRest()
        {
            lock (sync)
            {

                foreach (var (sentAs, writeDown) in nameless)
                    writeDown(sentAs, null);

                nameless.Clear();

            }
        }

        #endregion


        #region (private) SendAsync(Send, IdOf, Went)

        private async Task<T> SendAsync<T>(Func<Task<T>> Send, Func<T, String?> IdOf, Action<String> Went)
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
                        Went(id);

                    if (--underWay == 0)
                    {

                        foreach (var (room, sentAs, named) in putAside)
                            Settle(room, sentAs, named);

                        putAside.Clear();

                    }

                }
            }

        }

        #endregion

        #region (private) Settle(Room, SentAs, Named)

        private void Settle(String Room, String SentAs, String Named)
        {

            if (retractions.Remove(SentAs))
                return;

            TakeNameless(SentAs)?.Invoke(SentAs, Named);

            IsALine(Room, Named);

        }

        #endregion

        #region (private) GiveUpOnAsync(SentAs) / TakeNameless(SentAs)

        private async Task GiveUpOnAsync(String SentAs)
        {

            await Task.Delay(patience);

            lock (sync)
                TakeNameless(SentAs)?.Invoke(SentAs, null);

        }

        private Action<String, String?>? TakeNameless(String SentAs)
        {

            var index = nameless.FindIndex(line => line.SentAs == SentAs);

            if (index < 0)
                return null;

            var writeDown = nameless[index].WriteDown;
            nameless.RemoveAt(index);

            return writeDown;

        }

        #endregion

    }

}
