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

#endregion

namespace org.GraphDefined.Vanaheimr.XMPPConsole.Tests
{

    /// <summary>
    /// The OMEMO identity outlives the build it was made with.
    /// </summary>
    [TestFixture]
    public class OmemoStorePathTests
    {

        #region SetUp / TearDown

        private String  directory  = null!;
        private String  data       = null!;
        private String  former     = null!;

        [SetUp]
        public void Prepare()
        {
            directory  = Directory.CreateTempSubdirectory("xmppconsole-omemo-").FullName;
            data       = Path.Combine(directory, "data", "XMPPConsole");
            former     = Path.Combine(directory, "bin");
            Directory.CreateDirectory(former);
        }

        [TearDown]
        public void CleanUp()
            => Directory.Delete(directory, recursive: true);

        private const String Jid = "alice@example.org";

        #endregion


        [Test]
        public void AFreshStart_MovesNothing()
        {

            var file = OmemoStorePath.Prepare(Jid, data, former, out var movedFrom);

            Assert.Multiple(() =>
            {
                Assert.That(file,                    Is.EqualTo(Path.Combine(data, "omemo-alice_example.org.json")));
                Assert.That(movedFrom,               Is.Null);
                Assert.That(Directory.Exists(data),  Is.True);
                Assert.That(File.Exists(file),       Is.False, "An empty file here would be read as a broken store.");
            });

        }

        [Test]
        public void AStoreBesideTheProgram_IsBroughtAlong()
        {

            var old = Path.Combine(former, OmemoStorePath.FileNameFor(Jid));
            File.WriteAllText(old, "the identity");

            var file = OmemoStorePath.Prepare(Jid, data, former, out var movedFrom);

            Assert.Multiple(() =>
            {
                Assert.That(movedFrom,               Is.EqualTo(old));
                Assert.That(File.ReadAllText(file),  Is.EqualTo("the identity"));
                Assert.That(File.Exists(old),        Is.False, "Two copies are one device with two ratchets.");
            });

        }

        /// <summary>
        /// Two builds each brought a store of their own. The first one moved is
        /// the device the contacts know by now; the second may not replace it.
        /// </summary>
        [Test]
        public void AStoreAlreadyThere_IsNeverOverwritten()
        {

            var file  = OmemoStorePath.Prepare(Jid, data, former, out _);
            var old   = Path.Combine(former, OmemoStorePath.FileNameFor(Jid));
            File.WriteAllText(file, "in use");
            File.WriteAllText(old,  "another");

            OmemoStorePath.Prepare(Jid, data, former, out var movedFrom);

            Assert.Multiple(() =>
            {
                Assert.That(movedFrom,               Is.Null);
                Assert.That(File.ReadAllText(file),  Is.EqualTo("in use"));
                Assert.That(File.ReadAllText(old),   Is.EqualTo("another"));
            });

        }

        /// <summary>
        /// Asked at every start, and most of those have never heard of OMEMO.
        /// </summary>
        [Test]
        public void Asking_LeavesNothingBehind()
        {

            Assert.Multiple(() =>
            {
                Assert.That(OmemoStorePath.Exists(Jid, data, former),  Is.False);
                Assert.That(Directory.Exists(data),                    Is.False);
            });

            File.WriteAllText(Path.Combine(former, OmemoStorePath.FileNameFor(Jid)), "the identity");
            Assert.That(OmemoStorePath.Exists(Jid, data, former),      Is.True, "The one beside the program.");

            OmemoStorePath.Prepare(Jid, data, former, out _);
            Assert.That(OmemoStorePath.Exists(Jid, data, former),      Is.True, "The one brought along.");

        }

        [Test]
        public void AStore_BelongsToOneAtATime()
        {

            var file = OmemoStorePath.Prepare(Jid, data, former, out _);

            using (var first = OmemoStorePath.Claim(file))
            {
                Assert.That(first,                       Is.Not.Null);
                Assert.That(OmemoStorePath.Claim(file),  Is.Null, "Two programs would write the same ratchet.");
            }

            using var next = OmemoStorePath.Claim(file);
            Assert.That(next, Is.Not.Null, "Given back, it can be had again.");

        }

        [Test]
        public void TheDirectory_IsNotTheOneOfTheProgram()
        {

            if (Environment.GetEnvironmentVariable(OmemoStorePath.DirectoryVariable) is not null)
                Assert.Ignore($"{OmemoStorePath.DirectoryVariable} is set.");

            Assert.That(Path.TrimEndingDirectorySeparator(OmemoStorePath.DataDirectory()),
                        Is.Not.EqualTo(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory)));

        }

    }

}
