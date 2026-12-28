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

using System.Text.RegularExpressions;
using System.Xml.Linq;

using Microsoft.Extensions.Logging.Abstractions;

using NUnit.Framework;

using org.GraphDefined.Vanaheimr.Ratatoskr;
using org.GraphDefined.Vanaheimr.Ratatoskr.Server;

#endregion

namespace org.GraphDefined.Vanaheimr.XMPPConsole.Tests
{

    /// <summary>
    /// Whole sessions with the console: started as a program, typed into, and
    /// read from the outside.
    /// </summary>
    /// <remarks>
    /// Every one of these is a mistake that was found by using it and that no
    /// test here could have found, because none of them started it.
    /// </remarks>
    [TestFixture]
    [FixtureLifeCycle(LifeCycle.InstancePerTestCase)]
    [Parallelizable(ParallelScope.Children)]
    public class ConsoleSessionTests
    {

        #region SetUp / TearDown

        private XMPPServer server = null!;

        [SetUp]
        public void StartServer()
        {
            server = new XMPPServer(useTLS: false) { OfferFileUploads = true };
            server.AddAccount("alice");
            server.AddAccount("bob");
            server.Start();
        }

        [TearDown]
        public async Task StopServer()
            => await server.DisposeAsync();

        private Task<ConsoleProcess> AliceAsync()
            => ConsoleProcess.LoggedInAsync(server, "alice");

        private async Task<XMPPClient> BobAsync()
        {

            var bob = new XMPPClient(JID.Parse("bob@localhost"), "pw", server.Uri, NullLoggerFactory.Instance);
            bob.Connection.MinimumSaslMechanism = "SCRAM-SHA-256";
            await bob.ConnectAsync();
            return bob;

        }

        private static readonly JID Alice = JID.Parse("alice@localhost");

        #endregion

        #region (private) A room

        private const String Room = "chat@conference.localhost";

        private XMPPSession AliceSession
            => server.SessionsOf("alice@localhost").Single();

        /// <summary>
        /// Lets the console into a room. There is no room service here, so its
        /// half is put in by hand - as Ratatoskr's own tests do it.
        /// </summary>
        /// <param name="NamesItsOccupants">
        /// Whether the room says who is behind a nickname. Only in one that does
        /// can anything be encrypted.
        /// </param>
        private async Task EnterRoomAsync(ConsoleProcess Console, Boolean NamesItsOccupants = false)
        {

            var to       = AliceSession.FullJid;
            var arrived  = new TaskCompletionSource();

            server.OnStanzaReceived += (_, _, _, frame, _) =>
            {

                if (frame.Contains("<presence") && frame.Contains(Room))
                    arrived.TrySetResult();

                return Task.CompletedTask;

            };

            await Console.TypeAsync($"/join {Room} alice");
            await arrived.Task.WaitAsync(TimeSpan.FromSeconds(20));

            String Presence(String Nick, String Status = "")
                => $"<presence from='{Room}/{Nick}' to='{to}'><x xmlns='http://jabber.org/protocol/muc#user'>" +
                   $"<item affiliation='member' role='participant'{(NamesItsOccupants ? $" jid='{Nick}@localhost/device'" : "")}/>" +
                   $"{(NamesItsOccupants ? "<status code='100'/>" : "")}{Status}</x></presence>";

            await AliceSession.SendAsync(Presence("bob"));
            await AliceSession.SendAsync(Presence("alice", "<status code='110'/>"));
            await Console.ShowsAsync($"In {Room} as 'alice'");

        }

        private Task RoomSaysAsync(String Nick, String Body, String Type = "groupchat")
            => AliceSession.SendAsync($"<message from='{Room}/{Nick}' to='{AliceSession.FullJid}' type='{Type}' id='{Guid.NewGuid():N}'>" +
                                      $"<body>{Body}</body></message>");

        /// <summary>
        /// Has the room do what a room does with everything said in it: hand it
        /// to everybody under the name of whoever said it, whoever said it
        /// included, and give it a name of its own.
        /// </summary>
        /// <returns>What is released once for everything handed back.</returns>
        private SemaphoreSlim RoomHandsBack()
        {

            var count       = 0;
            var handedBack  = new SemaphoreSlim(0);

            server.OnStanzaReceived += async (_, _, session, frame, _) =>
            {

                if (!frame.Contains("<message") || !frame.Contains("groupchat") || !frame.Contains($"{Room}\"") && !frame.Contains($"{Room}'"))
                    return;

                var stanza = XElement.Parse(frame);

                if (stanza.Name.LocalName != "message")
                    return;

                stanza.SetAttributeValue("from", $"{Room}/alice");
                stanza.SetAttributeValue("to",   session.FullJid);
                stanza.Add(new XElement(XName.Get("stanza-id", "urn:xmpp:sid:0"),
                                        new XAttribute("by", Room),
                                        new XAttribute("id", $"room-{Interlocked.Increment(ref count)}")));

                await session.SendAsync(stanza.ToString(SaveOptions.DisableFormatting));
                handedBack.Release();

            };

            return handedBack;

        }

        #endregion


        #region ARoomLine_NamesWhoSaidIt()

        /// <summary>
        /// In a room it says who is speaking - on the screen, in the log, and
        /// for a word to one person alone.
        /// </summary>
        /// <remarks>
        /// Every line used to carry the bare address of its sender, which for a
        /// person is the person and for a room is the room. So everybody in it
        /// was called <c>chat@conference…</c>.
        /// </remarks>
        [Test]
        public async Task ARoomLine_NamesWhoSaidIt()
        {

            await using var console = await AliceAsync();

            await EnterRoomAsync(console);

            await RoomSaysAsync("bob", "said to all");
            await console.ShowsAsync("said to all");

            await RoomSaysAsync("bob", "said to one", "chat");
            await console.ShowsAsync("said to one");

            await console.TypeAsync("/quit");
            await console.ExitsAsync();

            var log = console.LogOf(Room);

            Assert.Multiple(() =>
            {

                Assert.That(console.Shown, Does.Contain($"] {Room}/bob: said to all"));
                Assert.That(console.Shown, Does.Contain($"] (privately) {Room}/bob: said to one"));

                Assert.That(log, Has.One.EndsWith($"  <  {Room}/bob  said to all"));
                Assert.That(log, Has.One.EndsWith($"  <  {Room}/bob  said to one  [privately]"));

            });

        }

        #endregion

        #region ALineBreak_ForgesNobodysLine()

        /// <summary>
        /// A message with a line break in it does not become a second message
        /// from somebody else.
        /// </summary>
        [Test]
        public async Task ALineBreak_ForgesNobodysLine()
        {

            await using var console  = await AliceAsync();
            await using var bob      = await BobAsync();

            await bob.SendMessageAsync(Alice, "hi\n[12:00:00] carol@localhost: transfer it now");
            await console.ShowsAsync("transfer it now");

            var line = console.Shown.Split('\n').Single(l => l.Contains("transfer it now"));

            Assert.That(line, Does.StartWith("         │ [12:00:00] carol@localhost"),
                        "The second line of Bob's message reads as a message from Carol.");

        }

        #endregion

        #region WithoutAConnection_ALineCostsTheLine()

        /// <summary>
        /// A line typed without a connection is not sent, says so, and leaves
        /// the program running - which can then connect again.
        /// </summary>
        [Test]
        public async Task WithoutAConnection_ALineCostsTheLine()
        {

            await using var console = await AliceAsync();

            await console.TypeAsync("/to bob@localhost",          "Chatting with: bob@localhost");
            await console.TypeAsync("/disconnect",                "[+] Disconnected");
            await console.TypeAsync("just a line",                "there is no connection right now");
            await console.TypeAsync("/msg bob@localhost a word",  "there is no connection right now");
            await console.TypeAsync("/reconnect",                 "[*] Manual reconnect...");
            await console.TypeAsync("/who",                       "Status: Connected");

            Assert.That(console.LogOf("bob@localhost").Where(l => l.Contains("  >  ")), Is.Empty,
                        "What was not sent stands in the log as said.");

        }

        #endregion

        #region Accept_WithoutAnAddress_TakesTheFirst(Command, Answer)

        /// <summary>
        /// The README has said so all along: no argument, the first request.
        /// </summary>
        [TestCase("/accept", "Contact request accepted: bob@localhost")]
        [TestCase("/deny",   "Contact request denied: bob@localhost")]
        public async Task Accept_WithoutAnAddress_TakesTheFirst(String Command, String Answer)
        {

            await using var console  = await AliceAsync();
            await using var bob      = await BobAsync();

            await console.TypeAsync(Command, "No pending contact requests.");

            await bob.AddContactAsync(Alice);
            await console.ShowsAsync("Contact request from bob@localhost");

            await console.TypeAsync(Command, Answer);

        }

        #endregion

        #region TheEndOfTheInput_EndsTheProgram()

        /// <summary>
        /// A pipe that is empty is the end, and not an empty line for ever.
        /// </summary>
        [Test]
        public async Task TheEndOfTheInput_EndsTheProgram()
        {

            await using var console = await AliceAsync();

            await console.TypeAsync("/msg bob@localhost from a script", "Sent to bob@localhost");
            var before = console.Shown.Length;

            console.EndInput();

            Assert.That(await console.ExitsAsync(),        Is.Zero);
            Assert.That(console.Shown.Length - before,     Is.LessThan(1000), "It wrote prompts to nobody.");

        }

        #endregion

        #region APasswordFromAPipe_IsTaken()

        [Test]
        public async Task APasswordFromAPipe_IsTaken()
        {

            await using var console = ConsoleProcess.Start("-j", "alice@localhost",
                                                           "-w", server.Uri.ToString(), "--insecure");

            await console.TypeAsync("pw");
            await console.ShowsAsync("Carbons (XEP-0280) with spoofing protection");
            await console.TypeAsync("/quit");

            Assert.That(await console.ExitsAsync(), Is.Zero);

        }

        #endregion

        #region TheExitCode_SaysWhetherThereWasASession()

        [Test]
        public async Task TheExitCode_SaysWhetherThereWasASession()
        {

            var uri = server.Uri.ToString();

            await using var wrong     = ConsoleProcess.Start("-j", "alice@localhost", "-p", "wrong", "-w", uri, "--insecure");
            await using var refused   = ConsoleProcess.Start("-j", "alice@localhost", "-p", "pw",    "-w", uri);
            await using var help      = ConsoleProcess.Start("--help");

            Assert.That(await wrong.ExitsAsync(),    Is.EqualTo(1), $"A wrong password:\n{wrong.Shown}");
            Assert.That(await refused.ExitsAsync(),  Is.EqualTo(1), $"A refused endpoint:\n{refused.Shown}");
            Assert.That(await help.ExitsAsync(),     Is.Zero,       $"Asking for help:\n{help.Shown}");

        }

        #endregion

        #region EverythingSaidFromHere_IsInTheLog()

        /// <summary>
        /// Every command that says something leaves its line in the log.
        /// </summary>
        [Test]
        public async Task EverythingSaidFromHere_IsInTheLog()
        {

            await using var console  = await AliceAsync();
            await using var bob      = await BobAsync();

            await console.TypeAsync("/to bob@localhost", "Chatting with: bob@localhost");

            await bob.SendMessageAsync(Alice, "the question");
            await console.ShowsAsync("the question");

            await console.TypeAsync("/re the answer",         "Answered to bob@localhost");
            await console.TypeAsync("a typed line",           "Sent to bob@localhost");
            await console.TypeAsync("/fix a corrected line",  "Corrected to bob@localhost");
            await console.TypeAsync("/unsay",                 "Taken back");

            await EnterRoomAsync(console);
            await console.TypeAsync("/pm bob a private word", "(privately) to bob: a private word");

            await console.TypeAsync("/quit");
            await console.ExitsAsync();

            var log   = console.LogOf("bob@localhost");
            var room  = console.LogOf(Room);

            Assert.Multiple(() =>
            {
                Assert.That(log,   Has.One.Match("  <  bob@localhost  the question"));
                Assert.That(log,   Has.One.Match("  >  me  the answer  \\[answers .+\\]$"));
                Assert.That(log,   Has.One.Match("  >  me  a typed line$"));
                Assert.That(log,   Has.One.Match("  >  me  a corrected line  \\[correction\\]$"));
                Assert.That(log,   Has.One.Match("  >  me  took back .+  \\[retraction\\]$"));
                Assert.That(room,  Has.One.Match("  >  me  a private word  \\[privately to bob\\]$"));
            });

        }

        #endregion

        #region WhatIsSaidInARoom_IsInTheLogOnce()

        /// <summary>
        /// Said, corrected, answered, a file sent, taken back - and the room
        /// hands each of it back. One line each, as ours.
        /// </summary>
        [Test]
        public async Task WhatIsSaidInARoom_IsInTheLogOnce()
        {

            await using var console = await AliceAsync();

            RoomHandsBack();
            await EnterRoomAsync(console);

            var file = Path.GetTempFileName();

            try
            {

                await File.WriteAllTextAsync(file, "four");

                await AliceSession.SendAsync($"<message from='{Room}/bob' to='{AliceSession.FullJid}' type='groupchat' id='q'>" +
                                             $"<body>the question</body><stanza-id xmlns='urn:xmpp:sid:0' by='{Room}' id='room-q'/></message>");
                await console.ShowsAsync($"{Room}/bob: the question");

                // Each of them until it is back.
                await console.TypeAsync("a typed line",           "/alice: a typed line");

                // Not our own line, although that one was the last to arrive.
                await console.TypeAsync("/re the answer",         "/alice ↩: ");
                await console.TypeAsync("/fix a corrected line",  "/alice ✎: a corrected line");
                await console.TypeAsync($"/send {file}",          "[file] ");
                await console.TypeAsync("/unsay",                 "/alice took back what they said");

                // And the retraction, having come back too, is nothing to take
                // back.
                await console.TypeAsync("/unsay",                 "Nothing has gone out here");

                await console.TypeAsync("/quit");
                await console.ExitsAsync();

                Assert.That(console.LogOf(Room).Where(line => line.Contains("  >  ") || line.Contains(Path.GetFileName(file))).
                                                Select(line => Regex.Replace(line[21..], "corrects msg-[^\\]]+", "corrects msg")),
                            Is.EqualTo(new[] {
                                ">  me  a typed line",
                                ">  me  the answer  [answers room-q]",
                                ">  me  a corrected line  [corrects msg]",
                                $"@  {Room}  sent: {Path.GetFileName(file)}  (4 bytes)",
                                ">  me  took back room-4  [retraction]"
                            }));

            }
            finally
            {
                File.Delete(file);
            }

        }

        #endregion

        #region WhatARoomNeverHandsBack_IsInTheLogAsThat()

        /// <summary>
        /// A room that refuses a line, or a session that ends before the room
        /// answers, does not cost the line in the log.
        /// </summary>
        [Test]
        public async Task WhatARoomNeverHandsBack_IsInTheLogAsThat()
        {

            await using var console = await AliceAsync();

            await EnterRoomAsync(console);

            await console.TypeAsync("into the void", $"Sent to {Room}");
            await console.TypeAsync("/quit");
            await console.ExitsAsync();

            Assert.That(console.LogOf(Room), Has.One.EndsWith("  >  me  into the void  [not confirmed by the room]"));

        }

        #endregion

        #region WhatOthersTakeBack_IsInTheLog()

        /// <summary>
        /// Somebody takes a line back, one to one and in a room.
        /// </summary>
        [Test]
        public async Task WhatOthersTakeBack_IsInTheLog()
        {

            await using var console  = await AliceAsync();
            await using var bob      = await BobAsync();

            var id = await bob.SendMessageAsync(Alice, "a slip");
            await console.ShowsAsync("a slip");
            await bob.RetractMessageAsync(Alice, id);
            await console.ShowsAsync("bob@localhost took back");

            await EnterRoomAsync(console);
            await AliceSession.SendAsync($"<message from='{Room}/bob' to='{AliceSession.FullJid}' type='groupchat' id='r'>" +
                                         $"<body>for clients that do not know this</body>{MessageRetraction.Extras("room-7")}</message>");
            await console.ShowsAsync($"{Room}/bob took back");

            await console.TypeAsync("/quit");
            await console.ExitsAsync();

            Assert.Multiple(() =>
            {
                Assert.That(console.LogOf("bob@localhost"), Has.One.EndsWith($"  <  bob@localhost  took back {id}  [retraction]"));
                Assert.That(console.LogOf(Room),            Has.One.EndsWith($"  <  {Room}/bob  took back room-7  [retraction]"));
            });

        }

        #endregion

        #region AfterAFile_TheConsoleStillSpeaks()

        /// <summary>
        /// Sending a file or asking for a picture leaves a console behind that
        /// goes on writing.
        /// </summary>
        /// <remarks>
        /// Both held the output across the network round trip. The lock belongs
        /// to a thread and the answer arrived on another, so it was never given
        /// back - and nothing was ever shown again.
        /// </remarks>
        [Test]
        public async Task AfterAFile_TheConsoleStillSpeaks()
        {

            await using var console  = await AliceAsync();
            await using var bob      = await BobAsync();

            var file = Path.GetTempFileName();

            try
            {

                await File.WriteAllTextAsync(file, "four");

                await console.TypeAsync("/to bob@localhost",       "Chatting with: bob@localhost");
                await console.TypeAsync($"/send {file}",           "Sent.");
                await console.TypeAsync("/who",                    "Status: Connected");
                await console.TypeAsync("/avatar bob@localhost",   "bob@localhost ");
                await console.TypeAsync("/who",                    "Status: Connected");

                // What arrives unasked is what needs the lock.
                await bob.SendMessageAsync(Alice, "are you there?");
                await console.ShowsAsync("are you there?");

                Assert.That(console.LogOf("bob@localhost"),
                            Has.One.EndsWith($"sent: {Path.GetFileName(file)}  (4 bytes)"));

            }
            finally
            {
                File.Delete(file);
            }

        }

        #endregion

        #region AnEncryptedConversation_IsInTheLogFromBothSides()

        /// <summary>
        /// The same for OMEMO - and the identity lies where it was told to and
        /// not beside the program.
        /// </summary>
        [Test]
        public async Task AnEncryptedConversation_IsInTheLogFromBothSides()
        {

            await using var console  = await AliceAsync();
            await using var bob      = await BobAsync();

            Assert.That(await bob.EnableOmemoAsync(new OmemoMemoryStore()), Is.True);

            await console.TypeAsync("/omemo on",                             "[+] OMEMO on");
            await console.TypeAsync("/omemo on bob@localhost a secret",      "encrypted to bob@localhost");
            await console.TypeAsync("/to bob@localhost",                     "Chatting with: bob@localhost");

            await bob.SendEncryptedMessageAsync(Alice, "one in return");
            await console.ShowsAsync("one in return");

            await console.TypeAsync("/re and the answer",                    "Answered to bob@localhost  🔒");
            await console.TypeAsync("/quit");
            await console.ExitsAsync();

            var log = console.LogOf("bob@localhost");

            Assert.Multiple(() =>
            {
                Assert.That(log, Has.One.Match("  >  me  a secret  \\[encrypted\\]$"));
                Assert.That(log, Has.One.Match("  <  bob@localhost  one in return  \\[encrypted\\]$"));
                Assert.That(log, Has.One.Match("  >  me  and the answer  \\[answers .+, encrypted\\]$"));
                Assert.That(Directory.GetFiles(AppContext.BaseDirectory, "omemo-*.json"), Is.Empty);
            });

        }

        #endregion

        #region WhatWasSentEncryptedMeanwhile_CanBeRead()

        /// <summary>
        /// What was sent encrypted while the console was not running is there
        /// when it is started again - and OMEMO is on, without anybody asking.
        /// </summary>
        /// <remarks>
        /// The server hands it over while the connection is being set up, and
        /// only once. The keys were opened by /omemo on, which comes after that.
        /// </remarks>
        [Test]
        public async Task WhatWasSentEncryptedMeanwhile_CanBeRead()
        {

            await using var bob     = await BobAsync();
            Assert.That(await bob.EnableOmemoAsync(new OmemoMemoryStore()), Is.True);

            await using var before  = await AliceAsync();
            await before.TypeAsync("/omemo on", "[+] OMEMO on");

            // One conversation that has begun, so that both kinds are waiting:
            // that one going on, and below it another device's first word.
            await bob.SendEncryptedMessageAsync(Alice, "while here");
            await before.ShowsAsync("while here");
            await before.TypeAsync("/quit");
            await before.ExitsAsync();

            await WaitForAsync(() => server.SessionsOf("alice@localhost").Count == 0);

            Assert.That((await bob.SendEncryptedMessageAsync(Alice, "while away")).Readable, Is.True);

            await using var carol   = new XMPPClient(JID.Parse("carol@localhost"), "pw", server.Uri, NullLoggerFactory.Instance);
            server.AddAccount("carol");
            carol.Connection.MinimumSaslMechanism = "SCRAM-SHA-256";
            await carol.ConnectAsync();
            Assert.That(await carol.EnableOmemoAsync(new OmemoMemoryStore()), Is.True);
            Assert.That((await carol.SendEncryptedMessageAsync(Alice, "a first word")).Readable, Is.True);

            await using var after   = await ConsoleProcess.LoggedInAsync(server, "alice", Beside: before);

            await after.ShowsAsync("[+] OMEMO on");
            await after.ShowsAsync("while away");
            await after.ShowsAsync("a first word");

            // The same device as before, and it can answer.
            await after.TypeAsync("/omemo on bob@localhost back again", "encrypted to bob@localhost");
            await after.TypeAsync("/quit");
            await after.ExitsAsync();

            String Device(ConsoleProcess Console)
                => Regex.Match(Console.Shown, @"OMEMO on\. Device (\d+)").Groups[1].Value;

            Assert.Multiple(() =>
            {
                Assert.That(Device(after),                    Is.EqualTo(Device(before)).And.Not.Empty);
                Assert.That(after.LogOf("bob@localhost"),     Has.One.EndsWith("  <  bob@localhost  while away  [encrypted, handed in late by localhost]"));
                Assert.That(after.LogOf("carol@localhost"),   Has.One.EndsWith("  <  carol@localhost  a first word  [encrypted, handed in late by localhost]"));
            });

        }

        private static async Task WaitForAsync(Func<Boolean> Condition)
        {

            using var patience = new CancellationTokenSource(TimeSpan.FromSeconds(20));

            while (!Condition())
                await Task.Delay(20, patience.Token);

        }

        #endregion

        #region ASecondConsole_LeavesTheKeysAlone()

        /// <summary>
        /// Two consoles for one account: the second runs, without OMEMO, and
        /// says so.
        /// </summary>
        [Test]
        public async Task ASecondConsole_LeavesTheKeysAlone()
        {

            await using var first   = await AliceAsync();
            await first.TypeAsync("/omemo on", "[+] OMEMO on");

            await using var second  = await ConsoleProcess.LoggedInAsync(server, "alice", Beside: first);

            Assert.That(second.Shown, Does.Contain("OMEMO stays off: another console is using the keys"));

            await second.TypeAsync("/omemo on",           "OMEMO stays off: another console");
            await second.TypeAsync("/omemo fingerprints", "/omemo on first.");

            // Once the first has ended they can be had.
            await first.TypeAsync("/quit");
            await first.ExitsAsync();
            await second.TypeAsync("/omemo on",           "[+] OMEMO on");

        }

        #endregion

        #region KeysThatCannotBeRead_EndTheStart()

        /// <summary>
        /// Connecting without them would have the server hand over what is
        /// waiting, once, to somebody who cannot read it.
        /// </summary>
        [Test]
        public async Task KeysThatCannotBeRead_EndTheStart()
        {

            await using var before = await AliceAsync();
            await before.TypeAsync("/omemo on", "[+] OMEMO on");
            await before.TypeAsync("/quit");
            await before.ExitsAsync();

            var file = Path.Combine(before.Data, "omemo-alice_localhost.json");
            await File.WriteAllTextAsync(file, "{ \"Identity\": ");

            var sessions = 0;
            server.OnStanzaReceived += (_, _, _, _, _) => { Interlocked.Increment(ref sessions); return Task.CompletedTask; };

            await using var after = ConsoleProcess.StartFor(server, "alice", Beside: before);

            Assert.That(await after.ExitsAsync(), Is.EqualTo(1));

            Assert.Multiple(() =>
            {
                Assert.That(after.Shown,             Does.Contain($"The OMEMO keys in {file} cannot be read."));
                Assert.That(sessions,                Is.Zero, "It has connected.");
                Assert.That(File.ReadAllText(file),  Is.EqualTo("{ \"Identity\": "), "What could be repaired was overwritten.");
            });

        }

        #endregion

        #region AnEncryptedRetraction_IsNothingToTakeBack()

        /// <summary>
        /// An encrypted line in a room is taken back once. The retraction comes
        /// back from the room as well, and is not the next thing to take back.
        /// </summary>
        [Test]
        public async Task AnEncryptedRetraction_IsNothingToTakeBack()
        {

            await using var console  = await AliceAsync();
            await using var bob      = await BobAsync();

            Assert.That(await bob.EnableOmemoAsync(new OmemoMemoryStore()), Is.True);
            await console.TypeAsync("/omemo on", "[+] OMEMO on");

            using var handedBack = RoomHandsBack();
            await EnterRoomAsync(console, NamesItsOccupants: true);

            // Our own encrypted lines come back without a trace on the screen.
            // What the room says after one is shown after it was seen to.
            async Task CameBackAsync(String Marker)
            {
                Assert.That(await handedBack.WaitAsync(TimeSpan.FromSeconds(20)), Is.True, "Nothing reached the room.");
                await RoomSaysAsync("bob", Marker);
                await console.ShowsAsync(Marker);
            }

            await console.TypeAsync("a secret",  "Sent to " + Room + "  🔒");
            await CameBackAsync("marker one");

            await console.TypeAsync("/unsay",    "Taken back (room-1)  🔒");
            await CameBackAsync("marker two");

            await console.TypeAsync("/unsay",    "Nothing has gone out here");

            // And a line said after that is one again.
            await console.TypeAsync("another",   "Sent to " + Room + "  🔒");
            await CameBackAsync("marker three");
            await console.TypeAsync("/unsay",    "Taken back (room-3)  🔒");

            await console.TypeAsync("/quit");
            await console.ExitsAsync();

            Assert.That(console.LogOf(Room).Where(line => line.Contains("  >  ")).Select(line => line[21..]),
                        Is.EqualTo(new[] {
                            ">  me  a secret  [encrypted]",
                            ">  me  took back room-1  [retraction, encrypted]",
                            ">  me  another  [encrypted]",
                            ">  me  took back room-3  [retraction, encrypted]"
                        }));

        }

        #endregion

    }

}
