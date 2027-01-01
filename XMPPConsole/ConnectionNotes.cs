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

using org.GraphDefined.Vanaheimr.Ratatoskr;

#endregion

namespace org.GraphDefined.Vanaheimr.XMPPConsole
{

    /// <summary>
    /// What is said about the connection, on the screen and in the log.
    /// </summary>
    /// <param name="Attempts">How often a lost connection is tried for.</param>
    /// <param name="KeepsTrying">Whether it is tried for until it is back, however often that is.</param>
    /// <remarks>
    /// The client reports every step, and one attempt is three of them:
    /// Reconnecting, Connecting, and Connected or Disconnected. So whether an
    /// attempt was the first, the last, or the one that led somewhere is in no
    /// single step, and has to be remembered from one to the next.
    ///
    /// <b>The log gets every step - for as long as somebody could want to read
    /// them.</b> An attempt every half minute is more than eight thousand lines a
    /// day, all of them the same. After the attempts that would have been the end
    /// of it otherwise, only what is new is written down: another reason, and the
    /// connection once it is back.
    ///
    /// An attempt made by hand is never tried for longer than the attempts last:
    /// somebody is sitting there waiting for the answer.
    /// </remarks>
    public sealed class ConnectionNotes(Int32 Attempts, Boolean KeepsTrying)
    {

        #region Data

        private readonly Lock       sync     = new();

        private          DateTime?  lostAt;
        private          Boolean    lost;
        private          Boolean    byHand   = true;
        private          Int32      tries;
        private          Boolean    quiet;
        private          String?    lastError;

        #endregion

        #region Changed(From, To, When)

        /// <summary>
        /// The connection went from one state to the next.
        /// </summary>
        /// <returns>What is to be said about it, where anything is.</returns>
        public (String? OnScreen, String? InTheLog) Changed(ConnectionState From, ConnectionState To, DateTime When)
        {
            lock (sync)
            {

                String? onScreen  = null;
                String? inTheLog  = $"connection: {From} -> {To}";

                switch (To)
                {

                    // Only somebody asking for it comes here straight away: the
                    // attempts of the client itself begin with Reconnecting.
                    case ConnectionState.Connecting when From == ConnectionState.Disconnected:
                        byHand  = true;
                        quiet   = false;
                        tries   = 0;
                        break;

                    case ConnectionState.Reconnecting:

                        tries++;

                        if (tries == 1)
                        {
                            lost     |= !byHand;
                            onScreen  = byHand
                                            ? "🔄 No connection yet, trying again..."
                                            : "🔄 Connection lost, trying to reconnect...";
                        }

                        if (quiet)
                            return (null, null);

                        if (tries > Attempts && GoesOn)
                        {
                            quiet = true;
                            return (null, $"connection: still away after {Attempts} attempts - trying on, and noted here again when it is back");
                        }

                        break;

                    case ConnectionState.Connected:

                        if (lost)
                            onScreen = "✅ Reconnect succeeded!";

                        if (quiet)
                            inTheLog += $", at attempt {tries}, away since {lostAt:yyyy-MM-dd HH:mm:ss}";

                        lost       = false;
                        byHand     = false;
                        quiet      = false;
                        tries      = 0;
                        lastError  = null;
                        break;

                    case ConnectionState.Disconnected when From == ConnectionState.Connected:
                        lostAt = When;
                        break;

                    // Called off while it was waiting for the next attempt.
                    case ConnectionState.Disconnected when From == ConnectionState.Reconnecting:
                        quiet = false;
                        break;

                    case ConnectionState.Disconnected when lost && tries >= Attempts && !GoesOn:
                        onScreen = $"❌ Given up after {Attempts} attempts, /reconnect tries again";
                        break;

                }

                return (onScreen, quiet ? null : inTheLog);

            }
        }

        private Boolean GoesOn
            => KeepsTrying && !byHand;

        #endregion

        #region Failed(Error)

        /// <summary>
        /// Something went wrong.
        /// </summary>
        /// <returns>
        /// What the log is to say about it: the reason, where it says nothing
        /// else any more and the reason is another one than before. A refused
        /// login ends the trying, and it would otherwise read as if it went on.
        /// </returns>
        public String? Failed(String Error)
        {
            lock (sync)
            {

                if (Error == lastError)
                    return null;

                lastError = Error;

                return quiet ? $"connection: {Error}" : null;

            }
        }

        #endregion

        #region CalledOff()

        /// <summary>
        /// Nobody wants the connection any more.
        /// </summary>
        /// <returns>
        /// What the log is to say about it, where it still says that the trying
        /// goes on: called off in the middle of an attempt, that attempt ends
        /// like every other.
        /// </returns>
        public String? CalledOff()
        {
            lock (sync)
            {

                if (!quiet)
                    return null;

                quiet = false;

                return "connection: no longer tried for";

            }
        }

        #endregion

    }

}
