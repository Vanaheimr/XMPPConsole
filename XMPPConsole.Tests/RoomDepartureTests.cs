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

using org.GraphDefined.Vanaheimr.Ratatoskr;

#endregion

namespace org.GraphDefined.Vanaheimr.XMPPConsole.Tests
{

    /// <summary>
    /// What the numbers beside a departure say about it.
    /// </summary>
    [TestFixture]
    public class RoomDepartureTests
    {

        #region OnlyWhatIsSaidToBeThat_IsThrownOut(...)

        /// <summary>
        /// Thrown out is only what the room calls that. Without a reason, for a
        /// fault or for a shutdown nobody wanted us out, and there is a way back.
        /// </summary>
        [TestCase(new[] { 110, 301 },       true,   "banned from")]
        [TestCase(new[] { 110, 301, 333 },  true,   "banned from")]
        [TestCase(new[] { 110, 307 },       true,   "kicked out of")]
        [TestCase(new[] { 110, 321 },       true,   "removed from")]
        [TestCase(new[] { 110, 322 },       true,   "removed from (members only now)")]
        [TestCase(new[] { 110, 332 },       false,  "removed from (the service is shutting down)")]
        [TestCase(new[] { 110, 333 },       false,  "removed from (a technical fault)")]
        [TestCase(new[] { 110, 307, 333 },  false,  "removed from (a technical fault)")]
        [TestCase(new[] { 110 },            false,  "removed from (no reason given)")]
        public void OnlyWhatIsSaidToBeThat_IsThrownOut(Int32[] Codes, Boolean ThrownOut, String Shown)
        {

            var why = new MucUserInfo(null, Codes);

            Assert.That(RoomDeparture.IsThrownOut(why),                 Is.EqualTo(ThrownOut));
            Assert.That(RoomDeparture.Describe(why, OnPurpose: false),  Is.EqualTo(Shown));

        }

        #endregion

        #region AskedFor_ItIsJustLeaving()

        /// <summary>
        /// The room answers a /part without a number as well.
        /// </summary>
        [Test]
        public void AskedFor_ItIsJustLeaving()
        {
            Assert.That(RoomDeparture.Describe(new MucUserInfo(null, [ 110 ]), OnPurpose: true),  Is.EqualTo("left"));
            Assert.That(RoomDeparture.Describe(null,                           OnPurpose: true),  Is.EqualTo("left"));
            Assert.That(RoomDeparture.IsThrownOut(null),                                          Is.False);
        }

        #endregion

    }

}
