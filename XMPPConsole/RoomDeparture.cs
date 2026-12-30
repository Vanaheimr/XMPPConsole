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

using org.GraphDefined.Vanaheimr.Ratatoskr;

#endregion

namespace org.GraphDefined.Vanaheimr.XMPPConsole
{

    /// <summary>
    /// XEP-0045: out of a room - whether that was meant for us, and what it is
    /// called.
    /// </summary>
    /// <remarks>
    /// <b>Several different things arrive as the same stanza</b>, and the numbers
    /// are the only thing that tells them apart. Reported as "you have left the
    /// room" they all read the same, and the one thing a person needs - whether
    /// coming back is worth trying - is the one thing that would be dropped.
    ///
    /// And not every number is the expected one. Prosody never says that it is
    /// shutting down: it ends one session after the other, the farewell of the
    /// first bounces off the second, and the second is removed for a technical
    /// fault. Taken for thrown out, that kept a console out of its rooms for good
    /// after a restart of the server. So thrown out is only what is said to be
    /// that, and a removal without any reason is not.
    /// </remarks>
    public static class RoomDeparture
    {

        /// <summary>
        /// Removed for a technical fault: something sent to us came back. Ratatoskr
        /// has no name for it.
        /// </summary>
        public const Int32 TechnicalFault = 333;

        #region IsThrownOut(Why)

        /// <summary>
        /// Whether somebody, or a rule of the room, wanted us out of it - so that
        /// going back by ourselves would be going against that.
        /// </summary>
        public static Boolean IsThrownOut(MucUserInfo? Why)
        {

            if (Why is null)
                return false;

            if (Why.Has(MucStatus.Banned))
                return true;

            // Asked before the kick: a fault may be reported as one, with both
            // numbers beside each other.
            if (Why.Has(MucStatus.Shutdown) || Why.Has(TechnicalFault))
                return false;

            return Why.Has(MucStatus.Kicked)                     ||
                   Why.Has(MucStatus.RemovedByAffiliationChange) ||
                   Why.Has(MucStatus.MembersOnly);

        }

        #endregion

        #region Describe(Why, OnPurpose)

        /// <summary>
        /// What happened, to be followed by the name of the room.
        /// </summary>
        /// <param name="OnPurpose">Whether we had asked to leave.</param>
        public static String Describe(MucUserInfo? Why, Boolean OnPurpose)

            => Why switch {
                   not null when Why.Has(MucStatus.Banned)                      => "banned from",
                   not null when Why.Has(MucStatus.Shutdown)                    => "removed from (the service is shutting down)",
                   not null when Why.Has(TechnicalFault)                        => "removed from (a technical fault)",
                   not null when Why.Has(MucStatus.Kicked)                      => "kicked out of",
                   not null when Why.Has(MucStatus.MembersOnly)                 => "removed from (members only now)",
                   not null when Why.Has(MucStatus.RemovedByAffiliationChange)  => "removed from",
                   _                                                            => OnPurpose ? "left" : "removed from (no reason given)"
               };

        #endregion

    }

}
