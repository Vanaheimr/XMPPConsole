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

        #region (private) A room after an outage

        /// <summary>
        /// The room answers whoever comes in from now on.
        /// </summary>
        /// <param name="Answer">
        /// What it says to this attempt - they are counted from one -, each of it
        /// a stanza without its address.
        /// </param>
        /// <returns>What was asked for: the address in the room, once for every attempt.</returns>
        private ConcurrentQueue<String> RoomAnswers(Func<Int32, String[]> Answer)
        {

            var asked = new ConcurrentQueue<String>();

            server.OnStanzaReceived += async (_, _, session, frame, _) =>
            {

                if (!frame.Contains("<presence") || !frame.Contains("http://jabber.org/protocol/muc") || !frame.Contains(Room))
                    return;

                asked.Enqueue(XElement.Parse(frame).Attribute("to")!.Value);

                foreach (var stanza in Answer(asked.Count))
                    await session.SendAsync(stanza.Replace(" from=", $" to='{session.FullJid}' from="));

            };

            return asked;

        }

        private static String IsPresent(String Nick, String Status = "")
            => $"<presence from='{Room}/{Nick}'><x xmlns='http://jabber.org/protocol/muc#user'>" +
               $"<item affiliation='member' role='participant'/>{Status}</x></presence>";

        private const String Yourself = "<status code='110'/>";

        /// <summary>
        /// Somebody is out of the room - and what stands beside that says why.
        /// </summary>
        private String Goes(String Nick, String Why)
            => IsPresent(Nick, Why).Replace("<presence ", $"<presence type='unavailable' to='{AliceSession.FullJid}' ");

        private static String Refuses(String Condition)
            => $"<presence from='{Room}/alice' type='error'><x xmlns='http://jabber.org/protocol/muc'/>" +
               $"<error type='cancel'><{Condition} xmlns='urn:ietf:params:xml:ns:xmpp-stanzas'/></error></presence>";

        private static String SaidBefore(String Nick, String Id, String Body)
            => $"<message from='{Room}/{Nick}' type='groupchat' id='{Id}'><body>{Body}</body>" +
               $"<delay xmlns='urn:xmpp:delay' from='{Room}' stamp='{DateTime.UtcNow.AddSeconds(-30):yyyy-MM-ddTHH:mm:ssZ}'/></message>";

        #endregion

        #region (private) References in the log

        /// <summary>
        /// Everything that names another line names one that is there, and only
        /// one.
        /// </summary>
        /// <param name="Expected">How many of them there are.</param>
        private static void EveryReferenceLeadsToALine(String[] Log, Int32 Expected)
        {

            var references = Log.SelectMany(line => Regex.Matches(line, "(?:took back|corrects|answers) ([^\\s,\\]]+)")).
                                 Select    (match => match.Groups[1].Value).
                                 ToArray();

            Assert.That(references, Has.Length.EqualTo(Expected), String.Join('\n', Log));

            foreach (var id in references)
                Assert.That(Log.Count(line => Regex.IsMatch(line, $"[\\[ ](?:id|sent as) {Regex.Escape(id)}[,\\]]")),
                            Is.EqualTo(1),
                            $"The line called '{id}' in:\n{String.Join('\n', Log)}");

        }

        /// <summary>
        /// The log without the ids, which are different every time.
        /// </summary>
        private static String WithoutIds(String Line)
            => Regex.Replace(Line, "msg-[^\\s,\\]]+", "msg");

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

                Assert.That(log, Has.One.Match($"  <  {Room}/bob  said to all  \\[sent as [^,]+\\]$"));
                Assert.That(log, Has.One.Match($"  <  {Room}/bob  said to one  \\[id [^,]+, privately\\]$"));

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

        #region AnOutage_IsSaidToBeOver()

        /// <summary>
        /// A connection that was lost and is back says both.
        /// </summary>
        /// <remarks>
        /// The second half was never shown: it waited for a step from trying to
        /// being connected, and there is always one in between.
        /// </remarks>
        [Test]
        public async Task AnOutage_IsSaidToBeOver()
        {

            await using var console = await AliceAsync();

            server.KillAllSessions();

            await console.ShowsAsync("Connection lost, trying to reconnect...");
            await console.ShowsAsync("Reconnect succeeded!");
            await console.TypeAsync ("/who", "Status: Connected");

        }

        #endregion

        #region AnOutageLongerThanTheAttempts_IsWaitedOutWhenAskedFor()

        /// <summary>
        /// After five attempts the console gives up and says so - and with
        /// --keep-reconnecting it goes on.
        /// </summary>
        /// <remarks>
        /// Both at once, because the five attempts take half a minute: they are
        /// 1, 2, 4, 8 and 16 seconds apart. The sixth would take another half,
        /// so what is waited for is that it is coming. That it leads somewhere
        /// is shown by Ratatoskr, where the waiting can be made shorter.
        /// </remarks>
        [Test]
        public async Task AnOutageLongerThanTheAttempts_IsWaitedOutWhenAskedFor()
        {

            // Otherwise the old stream would be taken up again, past the
            // binding that is about to be refused.
            server.OfferStreamManagement  = false;
            server.OfferBind2             = false;

            await using var gives  = await ConsoleProcess.LoggedInAsync(server, "alice");
            await using var keeps  = await ConsoleProcess.LoggedInAsync(server, "bob", null, "--keep-reconnecting");

            await gives.TypeAsync("/who", "Reconnect: up to 5 attempts");
            await keeps.TypeAsync("/who", "Reconnect: until it is back");

            // A server that is there and lets nobody in.
            server.FailBind = true;
            server.KillAllSessions();

            var within = TimeSpan.FromSeconds(75);

            await Task.WhenAll(
                      gives.ShowsAsync("Given up after 5 attempts, /reconnect tries again", Within: within),
                      keeps.ShowsAsync("Reconnect attempt 6 in",                            Within: within)
                  );

            await keeps.TypeAsync("/who",        "Status: Reconnecting");
            await keeps.TypeAsync("/disconnect", "[+] Disconnected");
            await gives.TypeAsync("/who",        "Status: Disconnected");

            // And by hand it goes on from there.
            server.FailBind = false;

            await gives.TypeAsync("/reconnect", "Reconnect succeeded!");

            Assert.Multiple(() =>
            {

                Assert.That(gives.Shown, Does.Not.Contain("Reconnect attempt 6"));
                Assert.That(keeps.Shown, Does.Not.Contain("Given up"));

                Assert.That(keeps.LogOf("_session"),
                            Has.One.Contains("connection: still away after 5 attempts"));

                // Calling it off is nothing that failed.
                Assert.That(keeps.LogOf("_session").Last(),
                            Does.EndWith("connection: Reconnecting -> Disconnected"));

            });

        }

        #endregion

        #region AfterAnOutage_TheConsoleIsBackInItsRoom(Before, Shown)

        /// <summary>
        /// Whoever was in a room before an outage is in it afterwards, reads what
        /// was said in between, and nothing of it twice.
        /// </summary>
        /// <remarks>
        /// A service that is started anew may put everybody out of the room first.
        /// Prosody does, and calls it a technical fault: that was taken for thrown
        /// out, and the console stayed outside for good.
        /// </remarks>
        /// <param name="Before">
        /// What stands beside the removal before the connection goes, or null when
        /// there is none.
        /// </param>
        [TestCase(null,                                          null)]
        [TestCase("<status code='332'/>",                        "removed from (the service is shutting down) " + Room)]
        [TestCase("<status code='333'/>",                        "removed from (a technical fault) "            + Room)]
        [TestCase("",                                            "removed from (no reason given) "              + Room)]
        public async Task AfterAnOutage_TheConsoleIsBackInItsRoom(String? Before, String? Shown)
        {

            server.OfferStreamResumption = false;

            await using var console = await AliceAsync();

            var sent = WhatGoesOut();

            await EnterRoomAsync(console);

            await AliceSession.SendAsync($"<message from='{Room}/bob' to='{AliceSession.FullJid}' type='groupchat' id='m1'><body>said before</body></message>");
            await console.ShowsAsync("said before");

            var asked = RoomAnswers(_ => [ IsPresent ("bob"),
                                           IsPresent ("alice", Yourself),
                                           SaidBefore("bob", "m1", "said before"),
                                           SaidBefore("bob", "m2", "said meanwhile") ]);

            if (Before is not null)
            {
                await AliceSession.SendAsync(Goes("alice", Yourself + Before));
                await console.ShowsAsync(Shown!);
            }

            server.KillAllSessions();

            await console.ShowsAsync($"Back in {Room} as 'alice', 2 present");
            await console.ShowsAsync("said meanwhile");
            await console.TypeAsync ("here again", $"Sent to {Room}");
            await console.TypeAsync ("/quit");
            await console.ExitsAsync();

            var log = console.LogOf(Room);

            Assert.Multiple(() =>
            {

                Assert.That(asked, Is.EqualTo(new[] { $"{Room}/alice" }));

                Assert.That(sent.Select(message => (message.To, message.Type, message.Text)),
                            Is.EqualTo(new[] { (Room, "groupchat", "here again") }));

                Assert.That(log, Has.One.Contains("said before"));
                Assert.That(log, Has.One.Contains("said meanwhile"));
                Assert.That(log, Has.One.Match   ("back in the room as 'alice', away since 20"));

            });

        }

        #endregion

        #region RemovedForAFault_TheConsoleGoesBack()

        /// <summary>
        /// Out of the room for a fault while the connection stands, the console
        /// goes back - also where the fault is reported as a kick -, and until
        /// then nothing is said there.
        /// </summary>
        [Test]
        public async Task RemovedForAFault_TheConsoleGoesBack()
        {

            await using var console = await AliceAsync();

            var sent = WhatGoesOut();

            await EnterRoomAsync(console);

            var asked = RoomAnswers(_ => [ IsPresent("bob"), IsPresent("alice", Yourself) ]);

            await AliceSession.SendAsync(Goes("alice", Yourself + "<status code='307'/><status code='333'/>"));
            await console.ShowsAsync("removed from (a technical fault)");
            await console.TypeAsync ("too early", $"this console is not back in {Room} yet");

            await console.ShowsAsync($"Back in {Room} as 'alice', 2 present");
            await console.TypeAsync ("here again", $"Sent to {Room}");

            Assert.That(asked,                              Is.EqualTo(new[] { $"{Room}/alice" }));
            Assert.That(sent.Select(message => message.Text), Is.EqualTo(new[] { "here again" }));

        }

        #endregion

        #region NotLetInForGood_IsNotCalledYet()

        /// <summary>
        /// Banned while away, nobody is trying to get in any more, and what is
        /// typed for the room says that and not "not yet".
        /// </summary>
        [Test]
        public async Task NotLetInForGood_IsNotCalledYet()
        {

            server.OfferStreamResumption = false;

            await using var console = await AliceAsync();

            var sent = WhatGoesOut();

            await EnterRoomAsync(console);

            var asked = RoomAnswers(_ => [ Refuses("forbidden") ]);

            server.KillAllSessions();

            await console.ShowsAsync($"Not back in {Room}: we are banned from it.");
            await console.TypeAsync ("to everybody", $"this console did not get back into {Room}: we are banned from it. /join {Room} tries again");
            await console.TypeAsync ("/rooms",       $"{Room}  as 'alice'  (not back in: we are banned from it)");

            Assert.That(asked,  Has.Count.EqualTo(1));
            Assert.That(sent,   Is.Empty);

        }

        #endregion

        #region ARoomWithoutASubject_LostNone()

        /// <summary>
        /// A room without a subject says so to everybody who comes in, and that is
        /// not the news that somebody removed it.
        /// </summary>
        [Test]
        public async Task ARoomWithoutASubject_LostNone()
        {

            await using var console = await AliceAsync();

            Task Subject(String Text)
                => AliceSession.SendAsync($"<message from='{Room}/bob' to='{AliceSession.FullJid}' type='groupchat'><subject>{Text}</subject></message>");

            await EnterRoomAsync(console);

            await Subject("");
            await RoomSaysAsync("bob", "come in");
            await console.ShowsAsync("come in");
            Assert.That(console.Shown, Does.Not.Contain("the subject was removed"));

            await Subject("on Friday");
            await console.ShowsAsync("subject: on Friday");
            await Subject("");
            await console.ShowsAsync("the subject was removed");

        }

        #endregion

        #region AStreamTakenUpAgain_LeavesTheRoomAlone()

        /// <summary>
        /// Where the server takes the old stream up again, nobody was ever out of
        /// the room, and nobody comes into it.
        /// </summary>
        [Test]
        public async Task AStreamTakenUpAgain_LeavesTheRoomAlone()
        {

            await using var console = await AliceAsync();

            var sent = WhatGoesOut();

            await EnterRoomAsync(console);

            var asked = RoomAnswers(_ => []);

            server.KillAllSessions();

            await console.ShowsAsync("Reconnect succeeded!");
            await console.TypeAsync ("still here", $"Sent to {Room}");

            Assert.That(sent.Single().Type,  Is.EqualTo("groupchat"));
            Assert.That(asked,               Is.Empty);

        }

        #endregion

        #region OutsideOfItsRoom_NothingIsSaidThere()

        /// <summary>
        /// While the room does not let us back in, what is typed for it goes
        /// nowhere and says so, and /part ends the waiting.
        /// </summary>
        /// <remarks>
        /// It went out as a word to the address of the room alone, was reported
        /// as sent, and stood in the log as said.
        /// </remarks>
        [Test]
        public async Task OutsideOfItsRoom_NothingIsSaidThere()
        {

            server.OfferStreamResumption = false;

            await using var console = await AliceAsync();

            var sent = WhatGoesOut();

            await EnterRoomAsync(console);

            _ = RoomAnswers(_ => [ Refuses("conflict") ]);

            server.KillAllSessions();

            await console.ShowsAsync($"Not back in {Room} yet: the name 'alice' is taken in there. Trying on.");

            var refused = $"this console is not back in {Room} yet";

            await console.TypeAsync("to everybody",               refused);
            await console.TypeAsync($"/msg {Room}/bob to one",    refused);
            await console.TypeAsync("/pm bob to one",             refused);
            await console.TypeAsync("/rooms",                     $"{Room}  as 'alice'  (not back in yet)");

            // Asking by hand takes the place of asking by itself.
            await console.TypeAsync($"/join {Room} alice",        "The name 'alice' is taken in there.");
            await console.TypeAsync("to everybody",               $"this console did not get back into {Room}: the name 'alice' is taken in there");
            await console.TypeAsync("/msg bob@localhost a word",  "Sent to bob@localhost");
            await console.TypeAsync("/part",                      $"Not going back into {Room}");
            await console.TypeAsync("/rooms",                     "In no room.");

            Assert.That(sent.Select(message => message.To), Is.EqualTo(new[] { "bob@localhost" }));
            Assert.That(console.LogOf(Room).Where(line => line.Contains("  >  ")), Is.Empty);

        }

        #endregion

        #region ThrownOutOfItsRoom_NothingIsSaidThere(Why, Shown, Refused)

        /// <summary>
        /// Out of a room without having left it, what is typed for it goes nowhere
        /// and says so - whatever the reason was.
        /// </summary>
        [TestCase("<status code='307'/>",                       "kicked out of",        "this console was kicked out of " + Room)]
        [TestCase("<status code='301'/>",                       "banned from",          "this console was banned from "   + Room)]
        [TestCase("<status code='321'/>",                       "removed from " + Room, "this console was removed from "  + Room)]
        [TestCase("<status code='322'/>",                       "(members only now)",   "this console was removed from "  + Room)]
        [TestCase("<destroy><reason>moved</reason></destroy>",  "has been taken down",  Room + " has been taken down")]
        public async Task ThrownOutOfItsRoom_NothingIsSaidThere(String Why, String Shown, String Refused)
        {

            await using var console = await AliceAsync();

            var sent = WhatGoesOut();

            await EnterRoomAsync(console);
            await AliceSession.SendAsync(Goes("alice", Yourself + Why));
            await console.ShowsAsync(Shown);

            var refused = $"Not done, {Refused}. /join {Room} asks to be let in again";

            await console.TypeAsync("to everybody",               refused);
            await console.TypeAsync($"/msg {Room}/bob to one",    refused);
            await console.TypeAsync("/pm bob to one",             refused);
            await console.TypeAsync("/rooms",                     $"{Room}  as 'alice'  (not in it any more)");
            await console.TypeAsync("/msg bob@localhost a word",  "Sent to bob@localhost");
            await console.TypeAsync("/part",                      $"Not going back into {Room}");
            await console.TypeAsync("/rooms",                     "In no room.");

            Assert.That(sent.Select(message => message.To), Is.EqualTo(new[] { "bob@localhost" }));
            Assert.That(console.LogOf(Room).Where(line => line.Contains("  >  ")), Is.Empty);

        }

        #endregion

        #region ThrownOutOfItsRoom_OnlyJoinGoesBack()

        /// <summary>
        /// An outage is no way back into a room that threw us out. /join is, and
        /// then there is nothing left that holds a line back.
        /// </summary>
        [Test]
        public async Task ThrownOutOfItsRoom_OnlyJoinGoesBack()
        {

            server.OfferStreamResumption = false;

            await using var console = await AliceAsync();

            var sent = WhatGoesOut();

            await EnterRoomAsync(console);
            await AliceSession.SendAsync(Goes("alice", Yourself + "<status code='307'/>"));
            await console.ShowsAsync("kicked out of");

            var asked = RoomAnswers(_ => [ IsPresent("bob"), IsPresent("alice", Yourself) ]);

            server.KillAllSessions();

            await console.ShowsAsync("Reconnect succeeded!");
            await console.TypeAsync ("anybody there", $"this console was kicked out of {Room}");
            Assert.That(asked, Is.Empty);

            // The first "In <room> as" was for the first time in there.
            await console.TypeAsync ($"/join {Room} alicia");
            await console.TypeAsync ("in again", $"Sent to {Room}");

            Assert.That(asked, Is.EqualTo(new[] { $"{Room}/alicia" }));
            Assert.That(sent.Select(message => (message.To, message.Type, message.Text)),
                        Is.EqualTo(new[] { (Room, "groupchat", "in again") }));

        }

        #endregion

        #region LeftByOneself_IsNotThrownOut()

        /// <summary>
        /// A room says goodbye to whoever leaves it with the same stanza.
        /// </summary>
        [Test]
        public async Task LeftByOneself_IsNotThrownOut()
        {

            await using var console = await AliceAsync();

            await EnterRoomAsync(console);

            server.OnStanzaReceived += async (_, _, session, frame, _) =>
            {
                if (frame.Contains("<presence") && frame.Contains("unavailable") && frame.Contains(Room))
                    await session.SendAsync(Goes("alice", Yourself));
            };

            await console.TypeAsync ("/part",  $"Left {Room}");
            await console.ShowsAsync($"] left {Room}");
            await console.TypeAsync ("/rooms", "In no room.");

        }

        #endregion

        #region AnEncryptedRoomThatIsNoneAnyMore_SaysSo()

        /// <summary>
        /// A room that was started anew has forgotten what it was set to. That
        /// lines go out in the clear from now on is said before the first one.
        /// </summary>
        [Test]
        public async Task AnEncryptedRoomThatIsNoneAnyMore_SaysSo()
        {

            server.OfferStreamResumption = false;

            await using var console = await AliceAsync();

            await console.TypeAsync("/omemo on", "[+] OMEMO on");
            await EnterRoomAsync(console, NamesItsOccupants: true);

            _ = RoomAnswers(_ => [ IsPresent("bob"), IsPresent("alice", Yourself) ]);

            server.KillAllSessions();

            await console.ShowsAsync($"Back in {Room} as 'alice'");
            await console.ShowsAsync($"What is said in {Room} went out encrypted before, and goes out in the clear now");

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
                Assert.That(log,   Has.One.Match("  <  bob@localhost  the question  \\[id [^,]+\\]$"));
                Assert.That(log,   Has.One.Match("  >  me  the answer  \\[id [^,]+, answers [^,]+\\]$"));
                Assert.That(log,   Has.One.Match("  >  me  a typed line  \\[id [^,]+\\]$"));
                Assert.That(log,   Has.One.Match("  >  me  a corrected line  \\[id [^,]+, corrects [^,]+\\]$"));
                Assert.That(log,   Has.One.Match("  >  me  took back .+  \\[retraction\\]$"));
                Assert.That(room,  Has.One.Match("  >  me  a private word  \\[id [^,]+, privately to bob\\]$"));
            });

            EveryReferenceLeadsToALine(log, 3);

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
                                                Select(line => WithoutIds(line[21..])),
                            Is.EqualTo(new[] {
                                ">  me  a typed line  [id room-1, sent as msg]",
                                ">  me  the answer  [id room-2, sent as msg, answers room-q]",
                                ">  me  a corrected line  [id room-3, sent as msg, corrects msg]",
                                $"@  {Room}  sent: {Path.GetFileName(file)}  (4 bytes)  [id room-4, sent as msg]",
                                ">  me  took back room-4  [retraction]"
                            }));

                EveryReferenceLeadsToALine(console.LogOf(Room), 3);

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

            await console.TypeAsync("into the void",       $"Sent to {Room}");
            await console.TypeAsync("/fix into the dark",  $"Corrected in {Room}");
            await console.TypeAsync("/quit");
            await console.ExitsAsync();

            Assert.That(console.LogOf(Room).Select(line => WithoutIds(line[21..])),
                        Is.EqualTo(new[] {
                            ">  me  into the void  [sent as msg, not confirmed by the room]",
                            ">  me  into the dark  [sent as msg, corrects msg, not confirmed by the room]"
                        }));

            EveryReferenceLeadsToALine(console.LogOf(Room), 1);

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
            await bob.CorrectLastMessageAsync("a step", Alice);
            await console.ShowsAsync("a step");
            await bob.RetractMessageAsync(Alice, id);
            await console.ShowsAsync("bob@localhost took back");

            await EnterRoomAsync(console);
            await AliceSession.SendAsync($"<message from='{Room}/bob' to='{AliceSession.FullJid}' type='groupchat' id='m'>" +
                                         $"<body>said there</body><stanza-id xmlns='urn:xmpp:sid:0' by='{Room}' id='room-7'/></message>");
            await AliceSession.SendAsync($"<message from='{Room}/bob' to='{AliceSession.FullJid}' type='groupchat' id='r'>" +
                                         $"<body>for clients that do not know this</body>{MessageRetraction.Extras("room-7")}</message>");
            await console.ShowsAsync($"{Room}/bob took back");

            await console.TypeAsync("/quit");
            await console.ExitsAsync();

            Assert.Multiple(() =>
            {
                Assert.That(console.LogOf("bob@localhost"), Has.One.EndsWith($"  <  bob@localhost  took back {id}  [retraction]"));
                Assert.That(console.LogOf(Room),            Has.One.EndsWith($"  <  {Room}/bob  said there  [id room-7, sent as m]"));
                Assert.That(console.LogOf(Room),            Has.One.EndsWith($"  <  {Room}/bob  took back room-7  [retraction]"));
            });

            EveryReferenceLeadsToALine(console.LogOf("bob@localhost"), 2);
            EveryReferenceLeadsToALine(console.LogOf(Room),            1);

        }

        #endregion

        #region AnIdFromOutside_SaysNothingElseInTheLog()

        /// <summary>
        /// Whoever sends a message chooses its id and its text, and neither can
        /// have the log say that it was encrypted.
        /// </summary>
        [Test]
        public async Task AnIdFromOutside_SaysNothingElseInTheLog()
        {

            await using var console = await AliceAsync();

            await AliceSession.SendAsync($"<message from='eve@localhost/x' to='{AliceSession.FullJid}' type='chat' id='1, encrypted'><body>by its id</body></message>");
            await AliceSession.SendAsync($"<message from='eve@localhost/x' to='{AliceSession.FullJid}' type='chat'><body>by its text  [encrypted]</body></message>");
            await console.ShowsAsync("by its text");

            await console.TypeAsync("/quit");
            await console.ExitsAsync();

            Assert.That(console.LogOf("eve@localhost").Select(line => line[21..]),
                        Is.EqualTo(new[] {
                            "<  eve@localhost  by its id  [id \"1, encrypted\"]",
                            "<  eve@localhost  by its text  [encrypted]  [no id]"
                        }));

        }

        #endregion

        #region WhatAnotherDeviceSays_IsInTheLogWithItsIds()

        /// <summary>
        /// Said, corrected and taken back on another device of the same person:
        /// it arrives here as a carbon, and what refers to a line leads to it.
        /// </summary>
        [Test]
        public async Task WhatAnotherDeviceSays_IsInTheLogWithItsIds()
        {

            await using var console  = await AliceAsync();
            await using var bob      = await BobAsync();
            await using var phone    = new XMPPClient(JID.Parse("alice@localhost"), "pw", server.Uri, NullLoggerFactory.Instance);

            phone.Connection.MinimumSaslMechanism = "SCRAM-SHA-256";
            await phone.ConnectAsync();

            var bobs = JID.Parse("bob@localhost");

            var id   = await phone.SendMessageAsync(bobs, "from the phone");
            await console.ShowsAsync("from the phone");
            await phone.CorrectLastMessageAsync("from my phone", bobs);
            await console.ShowsAsync("from my phone");
            await phone.RetractMessageAsync(bobs, id);
            await phone.SendMessageAsync(bobs, "and that was it");
            await console.ShowsAsync("and that was it");

            await console.TypeAsync("/quit");
            await console.ExitsAsync();

            var log = console.LogOf("bob@localhost");

            Assert.That(log.Where(line => line.Contains("  >  ")).Select(line => WithoutIds(line[21..])),
                        Is.EqualTo(new[] {
                            ">  me  from the phone  [id msg, carbon]",
                            ">  me  from my phone  [id msg, carbon, corrects msg]",
                            ">  me  took back msg  [carbon, retraction]",
                            ">  me  and that was it  [id msg, carbon]"
                        }));

            EveryReferenceLeadsToALine(log, 2);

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
                            Has.One.Match($"sent: {Path.GetFileName(file)}  \\(4 bytes\\)  \\[id [^,]+\\]$"));

            }
            finally
            {
                File.Delete(file);
            }

        }

        #endregion

        #region (private) WhatGoesOut()

        /// <summary>
        /// Every message with a text that leaves the console: to whom, of which
        /// type, what it says or takes back - and its id.
        /// </summary>
        private ConcurrentQueue<(String To, String Type, String Text, String Id)> WhatGoesOut()
        {

            var sent = new ConcurrentQueue<(String, String, String, String)>();

            server.OnStanzaReceived += (_, _, session, frame, _) =>
            {

                if (session.FullJid?.ToString()?.StartsWith("alice@") == true && frame.Contains("<body"))
                {

                    var stanza   = XElement.Parse(frame);
                    var retract  = stanza.Elements().FirstOrDefault(element => element.Name.LocalName == "retract");

                    sent.Enqueue((stanza.Attribute("to")!.Value,
                                  stanza.Attribute("type")?.Value ?? "normal",
                                  retract is not null
                                      ? $"took back {retract.Attribute("id")!.Value}"
                                      : stanza.Elements().First(element => element.Name.LocalName == "body").Value,
                                  stanza.Attribute("id")!.Value));

                }

                return Task.CompletedTask;

            };

            return sent;

        }

        #endregion

        #region (private) FilesAreFetchedOverHTTPS() / NoKeyIn(Texts)

        /// <summary>
        /// Has the upload service name an https address to fetch a file from, as
        /// a real one does. Only on such an address goes a key.
        /// </summary>
        /// <remarks>
        /// The server here speaks http, and a certificate of its own the console
        /// would not trust. So the file is put where the server says, and only the
        /// address to fetch it from is another. The answer is given before the
        /// server gives its own, and the first one counts.
        /// </remarks>
        private void FilesAreFetchedOverHTTPS()
            => server.OnStanzaReceived += async (_, _, session, frame, _) =>
               {

                   if (!frame.Contains("<iq") || !frame.Contains("<request") || !frame.Contains("urn:xmpp:http:upload:0"))
                       return;

                   var stanza  = XElement.Parse(frame);
                   var answer  = server.Upload!.Answer(frame,
                                                       stanza.Attribute("id")!.  Value,
                                                       stanza.Attribute("type")!.Value,
                                                       session.FullJid?.ToString())!;

                   await session.SendAsync(answer.Replace("<get url='http://", "<get url='https://"));

               };

        /// <summary>
        /// The key of an encrypted file travels in its address, and is nowhere
        /// to be read afterwards.
        /// </summary>
        private static void NoKeyIn(ConsoleProcess Console, String LogOf, String Address)
        {

            var key = new Uri(Address).Fragment.TrimStart('#');

            Assert.Multiple(() =>
            {
                Assert.That(Address,                                    Does.StartWith("aesgcm://"));
                Assert.That(key,                                        Has.Length.EqualTo(88));
                Assert.That(Console.Shown,                              Does.Not.Contain(key), "On the screen.");
                Assert.That(String.Join('\n', Console.LogOf(LogOf)),    Does.Not.Contain(key), "In the log.");
            });

        }

        #endregion

        #region AFile_CanBeTakenBack(Option)

        /// <summary>
        /// A file is something said as well: taken back is the file, and not the
        /// line before it - encrypted or not.
        /// </summary>
        [TestCase("")]
        [TestCase("-e ")]
        public async Task AFile_CanBeTakenBack(String Option)
        {

            FilesAreFetchedOverHTTPS();

            await using var console  = await AliceAsync();
            await using var bob      = await BobAsync();

            var sent = WhatGoesOut();
            var file = Path.GetTempFileName();

            try
            {

                await File.WriteAllTextAsync(file, "four");

                await console.TypeAsync("/to bob@localhost",  "Chatting with: bob@localhost");
                await console.TypeAsync("a line to be kept",      "Sent to bob@localhost");
                await console.TypeAsync($"/send {Option}{file}",  "Sent.");
                await console.TypeAsync("/unsay",                 "Taken back");
                await console.TypeAsync("/unsay",                 "Nothing has gone out here");
                await console.TypeAsync("/quit");
                await console.ExitsAsync();

                var all = sent.ToArray();

                Assert.That(all, Has.Length.EqualTo(3));
                Assert.That(all[2].Text, Is.EqualTo($"took back {all[1].Id}"));

                EveryReferenceLeadsToALine(console.LogOf("bob@localhost"), 1);

                if (Option.Length > 0)
                    NoKeyIn(console, "bob@localhost", all[1].Text);

            }
            finally
            {
                File.Delete(file);
            }

        }

        #endregion

        #region WithOMEMO_TheKeyOfAFileTravelsEncrypted()

        /// <summary>
        /// The key of an encrypted file is in the message about it. With OMEMO on,
        /// that one goes encrypted too and is taken back encrypted - to one person
        /// and in a room.
        /// </summary>
        /// <remarks>
        /// It went in the clear, in an encrypted room as well, and the server that
        /// carried it could read the file.
        /// </remarks>
        [Test]
        public async Task WithOMEMO_TheKeyOfAFileTravelsEncrypted()
        {

            await using var console  = await AliceAsync();
            await using var bob      = await BobAsync();

            Assert.That(await bob.EnableOmemoAsync(new OmemoMemoryStore()), Is.True);
            await console.TypeAsync("/omemo on", "[+] OMEMO on");

            FilesAreFetchedOverHTTPS();

            var atBob = new ConcurrentQueue<XMPPMessage>();
            bob.OnEncryptedMessage += (_, _, message, _, _) => { atBob.Enqueue(message); return Task.CompletedTask; };

            var frames = new ConcurrentQueue<String>();
            server.OnStanzaReceived += (_, _, _, frame, _) => { frames.Enqueue(frame); return Task.CompletedTask; };

            using var handedBack = RoomHandsBack();
            await EnterRoomAsync(console, NamesItsOccupants: true);

            // An encrypted line comes back without a trace on the screen. What bob
            // says after it is shown after it was seen to.
            async Task CameBackAsync(String Marker)
            {
                Assert.That(await handedBack.WaitAsync(TimeSpan.FromSeconds(20)), Is.True, "Nothing reached the room.");
                await RoomSaysAsync("bob", Marker);
                await console.ShowsAsync(Marker);
            }

            var file = Path.GetTempFileName();

            try
            {

                await File.WriteAllTextAsync(file, "four");

                await console.TypeAsync("a secret",          $"Sent to {Room}  🔒");
                await CameBackAsync("marker one");
                await console.TypeAsync($"/send -e {file}",  "Sent.  🔒");
                await CameBackAsync("marker two");
                await console.TypeAsync("/unsay",            "Taken back (room-2)  🔒");
                await CameBackAsync("marker three");
                await console.TypeAsync("/unsay",            "Nothing has gone out here");

                await console.TypeAsync("/to bob@localhost",  "Chatting with: bob@localhost");
                await console.TypeAsync("a line before",      "Sent to bob@localhost  🔒");
                await console.TypeAsync($"/send -e {file}",   "Sent.  🔒");
                await console.TypeAsync("/unsay",             "  🔒");
                await console.TypeAsync("/unsay",             "Nothing has gone out here");

                await WaitForAsync(() => atBob.Count == 3);
                await console.TypeAsync("/quit");
                await console.ExitsAsync();

                var received = atBob.ToArray();

                Assert.Multiple(() =>
                {
                    Assert.That(received[1].IsFile,      Is.True);
                    Assert.That(received[2].RetractsId,  Is.EqualTo(received[1].MessageId));
                    Assert.That(frames,                  Has.None.Contains("aesgcm"), "The key went in the clear.");
                    Assert.That(frames,                  Has.None.Contains("<retract"));
                });

                NoKeyIn(console, "bob@localhost", received[1].Body);

                var name = Path.GetFileName(file);

                Assert.That(console.LogOf(Room).Where(line => !line.Contains("marker")).Select(line => WithoutIds(line[21..])),
                            Is.EqualTo(new[] {
                                ">  me  a secret  [id room-1, sent as msg, encrypted]",
                                $"@  {Room}  sent: {name}  (4 bytes, encrypted)  [id room-2, sent as msg, encrypted]",
                                ">  me  took back room-2  [retraction, encrypted]"
                            }));

                Assert.That(console.LogOf("bob@localhost").Select(line => WithoutIds(line[21..])),
                            Is.EqualTo(new[] {
                                ">  me  a line before  [id msg, encrypted]",
                                $"@  bob@localhost  sent: {name}  (4 bytes, encrypted)  [id msg, encrypted]",
                                ">  me  took back msg  [retraction, encrypted]"
                            }));

                EveryReferenceLeadsToALine(console.LogOf(Room),             1);
                EveryReferenceLeadsToALine(console.LogOf("bob@localhost"),  1);

            }
            finally
            {
                File.Delete(file);
            }

        }

        #endregion

        #region AKeyNobodyCanBeGiven_IsNotSentInTheClear()

        /// <summary>
        /// With OMEMO on and nobody there who could read the message, it does not
        /// go in the clear instead. What is taken back then is the line before.
        /// </summary>
        [Test]
        public async Task AKeyNobodyCanBeGiven_IsNotSentInTheClear()
        {

            await using var console  = await AliceAsync();
            await using var bob      = await BobAsync();

            FilesAreFetchedOverHTTPS();
            await console.TypeAsync("/omemo on", "[+] OMEMO on");

            var sent = WhatGoesOut();
            var file = Path.GetTempFileName();

            try
            {

                await File.WriteAllTextAsync(file, "four");

                await console.TypeAsync("/to bob@localhost",  "Chatting with: bob@localhost");
                await console.TypeAsync("the line before",    "Sent to bob@localhost");
                await console.TypeAsync($"/send -e {file}",   "nobody was told where");
                await console.TypeAsync("/unsay",             "Taken back");
                await console.TypeAsync("/quit");
                await console.ExitsAsync();

                var all = sent.ToArray();

                Assert.Multiple(() =>
                {
                    Assert.That(console.Shown,                         Does.Contain("Not sent: bob@localhost publishes no OMEMO device"));
                    Assert.That(all.Select(message => message.Text),   Is.EqualTo(new[] { "the line before", $"took back {all[0].Id}" }));
                    Assert.That(console.LogOf("bob@localhost"),        Has.None.Contains(Path.GetFileName(file)));
                });

            }
            finally
            {
                File.Delete(file);
            }

        }

        #endregion

        #region WhereNothingCanBeEncrypted_TheKeyGoesInTheClear_AndThatIsSaid()

        /// <summary>
        /// In a room that does not name everybody, and to one occupant, nothing
        /// can be encrypted. There the file goes as a line does, and it is said
        /// what that costs.
        /// </summary>
        [Test]
        public async Task WhereNothingCanBeEncrypted_TheKeyGoesInTheClear_AndThatIsSaid()
        {

            await using var console = await AliceAsync();

            FilesAreFetchedOverHTTPS();
            await console.TypeAsync("/omemo on", "[+] OMEMO on");

            RoomHandsBack();
            await EnterRoomAsync(console);

            var sent = WhatGoesOut();
            var file = Path.GetTempFileName();

            try
            {

                await File.WriteAllTextAsync(file, "four");

                await console.TypeAsync($"/send -e {file}",  "[encrypted file] ");
                await console.ShowsAsync("Sent.  (its key in the clear: this room is semi-anonymous");
                await console.TypeAsync("/unsay",            "Taken back (room-1)");

                await console.TypeAsync($"/to {Room}/bob",   $"Chatting with: {Room}/bob");
                await console.TypeAsync($"/send -e {file}",  "Sent.  (its key in the clear: one occupant");
                await console.TypeAsync("/unsay",            "Taken back (msg-");

                await console.TypeAsync("/quit");
                await console.ExitsAsync();

                var all = sent.ToArray();

                Assert.That(all.Select(message => (message.To, message.Type)),
                            Is.EqualTo(new[] {
                                (Room,           "groupchat"),
                                (Room,           "groupchat"),
                                ($"{Room}/bob",  "chat"),
                                ($"{Room}/bob",  "chat")
                            }));

                Assert.That(all[1].Text, Is.EqualTo("took back room-1"));
                Assert.That(all[3].Text, Is.EqualTo($"took back {all[2].Id}"));

                NoKeyIn(console, Room, all[0].Text);
                NoKeyIn(console, Room, all[2].Text);

            }
            finally
            {
                File.Delete(file);
            }

        }

        #endregion

        #region AFileThatArrivesEncrypted_IsShownAsOne()

        /// <summary>
        /// A file whose address arrives encrypted is shown as a file, and without
        /// its key - like one whose address arrives in the clear.
        /// </summary>
        [Test]
        public async Task AFileThatArrivesEncrypted_IsShownAsOne()
        {

            await using var console  = await AliceAsync();
            await using var bob      = await BobAsync();

            FilesAreFetchedOverHTTPS();

            Assert.That(await bob.EnableOmemoAsync(new OmemoMemoryStore()), Is.True);
            await console.TypeAsync("/omemo on", "[+] OMEMO on");

            using var content = new MemoryStream([1, 2, 3, 4]);

            var sent = await bob.SendOmemoFileAsync(Alice, content, "plan.pdf");

            Assert.That(sent.Sent, Is.True);
            await console.ShowsAsync("[encrypted file] https://");

            // Written before it is shown, and beside that a line about the file.
            Assert.That(console.LogOf("bob@localhost"),
                        Has.Some.Contains("  <  bob@localhost  https://").And.Contains("key not recorded"));

            NoKeyIn(console, "bob@localhost", sent.Upload.Url!.OriginalString);

        }

        #endregion

        #region AnEncryptedFileWithoutHTTPS_IsNotSent()

        /// <summary>
        /// Where files are fetched over http, no key goes on their address. The
        /// file is up by then and nobody is told, which is said - and what is taken
        /// back is the line before, the last thing that did go out.
        /// </summary>
        [Test]
        public async Task AnEncryptedFileWithoutHTTPS_IsNotSent()
        {

            await using var console  = await AliceAsync();
            await using var bob      = await BobAsync();

            var sent = WhatGoesOut();
            var file = Path.GetTempFileName();

            try
            {

                await File.WriteAllTextAsync(file, "four");

                await console.TypeAsync("/to bob@localhost",  "Chatting with: bob@localhost");
                await console.TypeAsync("the line before",    "Sent to bob@localhost");
                await console.TypeAsync($"/send -e {file}",   "Not sent: this server hands files out over http");
                await console.TypeAsync("/unsay",             "Taken back");
                await console.TypeAsync("/quit");
                await console.ExitsAsync();

                var all = sent.ToArray();

                Assert.That(all.Select(message => message.Text),
                            Is.EqualTo(new[] { "the line before", $"took back {all[0].Id}" }));

                Assert.That(console.LogOf("bob@localhost"), Has.None.Contains(Path.GetFileName(file)));

            }
            finally
            {
                File.Delete(file);
            }

        }

        #endregion

        #region APrivateWord_StaysPrivate()

        /// <summary>
        /// What is said to one occupant of a room, corrected and taken back
        /// reaches that one and never the room - and what was said to everybody
        /// is taken back in front of everybody.
        /// </summary>
        [Test]
        public async Task APrivateWord_StaysPrivate()
        {

            await using var console = await AliceAsync();

            var sent = WhatGoesOut();

            RoomHandsBack();
            await EnterRoomAsync(console);

            await console.TypeAsync("said to all",                 "/alice: said to all");
            await console.TypeAsync($"/msg {Room}/bob by command", "Sent to");

            // In the room it is the line said to the room.
            await console.TypeAsync("/unsay",                      "Taken back (room-1)");
            await console.TypeAsync("/unsay",                      "Nothing has gone out here");

            // And with him it is the one said to him.
            await console.TypeAsync($"/to {Room}/bob",             $"Chatting with: {Room}/bob");
            await console.TypeAsync("/unsay",                      "Taken back (msg-");
            await console.TypeAsync("in confidence",               "Sent to");
            await console.TypeAsync("/fix in all confidence",      "Corrected to");
            await console.TypeAsync("/unsay",                      "Taken back (msg-");
            await console.TypeAsync("/unsay",                      "Nothing has gone out here");

            await console.TypeAsync("/quit");
            await console.ExitsAsync();

            var all = sent.ToArray();

            Assert.That(all.Select(message => (message.To, message.Type, message.Text)),
                        Is.EqualTo(new[] {
                            (Room,           "groupchat",  "said to all"),
                            ($"{Room}/bob",  "chat",       "by command"),
                            (Room,           "groupchat",  "took back room-1"),
                            ($"{Room}/bob",  "chat",       $"took back {all[1].Id}"),
                            ($"{Room}/bob",  "chat",       "in confidence"),
                            ($"{Room}/bob",  "chat",       "in all confidence"),
                            ($"{Room}/bob",  "chat",       $"took back {all[4].Id}")
                        }));

            EveryReferenceLeadsToALine(console.LogOf(Room), 4);

        }

        #endregion

        #region AFileForOne_StaysPrivate(Option, Size)

        /// <summary>
        /// The same for a file.
        /// </summary>
        [TestCase("",     "4 bytes")]
        [TestCase("-e ",  "4 bytes, encrypted")]
        public async Task AFileForOne_StaysPrivate(String Option, String Size)
        {

            FilesAreFetchedOverHTTPS();

            await using var console = await AliceAsync();

            var sent = WhatGoesOut();
            var file = Path.GetTempFileName();

            try
            {

                await File.WriteAllTextAsync(file, "four");
                await EnterRoomAsync(console);

                await console.TypeAsync($"/to {Room}/bob",        $"Chatting with: {Room}/bob");
                await console.TypeAsync($"/send {Option}{file}",  "Sent.");
                await console.TypeAsync("/unsay",                 "Taken back (msg-");
                await console.TypeAsync("/quit");
                await console.ExitsAsync();

                Assert.That(sent.Select(message => (message.To, message.Type)),
                            Is.EqualTo(new[] { ($"{Room}/bob", "chat"), ($"{Room}/bob", "chat") }));

                Assert.That(console.LogOf(Room), Has.One.Match($"sent: {Path.GetFileName(file)}  \\({Size}\\)  \\[id [^,]+, privately to bob\\]$"));

                Assert.That(sent.Last().Text, Is.EqualTo($"took back {sent.First().Id}"));

                if (Option.Length > 0)
                    NoKeyIn(console, Room, sent.First().Text);

            }
            finally
            {
                File.Delete(file);
            }

        }

        #endregion

        #region WithOMEMO_ALineToOnePersonGoesEncrypted()

        /// <summary>
        /// With OMEMO on, what is said to one person goes encrypted without being
        /// asked to - typed, by /msg and as an answer, corrected and taken back.
        /// </summary>
        /// <remarks>
        /// Only /omemo on with an address and a text encrypted. A typed line went in
        /// the clear, and nothing said so.
        /// </remarks>
        [Test]
        public async Task WithOMEMO_ALineToOnePersonGoesEncrypted()
        {

            await using var console  = await AliceAsync();
            await using var bob      = await BobAsync();

            Assert.That(await bob.EnableOmemoAsync(new OmemoMemoryStore()), Is.True);
            await console.TypeAsync("/omemo on", "[+] OMEMO on");

            var atBob = new ConcurrentQueue<XMPPMessage>();
            bob.OnEncryptedMessage += (_, _, message, _, _) => { atBob.Enqueue(message); return Task.CompletedTask; };

            var sent = WhatGoesOut();

            await bob.SendMessageAsync(Alice, "the question");
            await console.ShowsAsync("the question");

            await console.TypeAsync("/msg bob@localhost by command",  "Sent to bob@localhost  🔒");
            await console.TypeAsync("/to bob@localhost",              "Chatting with: bob@localhost");
            await console.TypeAsync("/re the answer",                 "Answered to bob@localhost  🔒");
            await console.TypeAsync("a typed line",                   "Sent to bob@localhost  🔒");
            await console.TypeAsync("/fix a corrected line",          "Corrected to bob@localhost  🔒");
            await console.TypeAsync("/unsay",                         "  🔒");

            await WaitForAsync(() => atBob.Count == 5);
            await console.TypeAsync("/quit");
            await console.ExitsAsync();

            var received = atBob.ToArray();

            Assert.Multiple(() =>
            {
                Assert.That(received[0].Text,        Is.EqualTo("by command"));
                Assert.That(received[1].Text,        Does.Contain("the answer"));
                Assert.That(received[2].Text,        Is.EqualTo("a typed line"));
                Assert.That(received[3].Text,        Is.EqualTo("a corrected line"));
                Assert.That(received[4].RetractsId,  Is.EqualTo(received[2].MessageId));
                Assert.That(sent.Select(message => message.Text), Has.None.Contains("by command").
                                                                  And.None.Contains("the answer").
                                                                  And.None.Contains("line"));
            });

            Assert.That(console.LogOf("bob@localhost").Where(line => line.Contains("  >  ")).Select(line => WithoutIds(line[21..])),
                        Is.EqualTo(new[] {
                            ">  me  by command  [id msg, encrypted]",
                            ">  me  the answer  [id msg, answers msg, encrypted]",
                            ">  me  a typed line  [id msg, encrypted]",
                            ">  me  a corrected line  [id msg, corrects msg, encrypted]",
                            ">  me  took back msg  [retraction, encrypted]"
                        }));

        }

        #endregion

        #region WhoHasNoOMEMO_IsWrittenToInTheClear_AndThatIsSaid()

        /// <summary>
        /// Somebody without OMEMO can still be written to, and the line says that it
        /// went in the clear - to one occupant of a room as well.
        /// </summary>
        [Test]
        public async Task WhoHasNoOMEMO_IsWrittenToInTheClear_AndThatIsSaid()
        {

            await using var console  = await AliceAsync();
            await using var bob      = await BobAsync();

            await console.TypeAsync("/omemo on", "[+] OMEMO on");

            var sent = WhatGoesOut();

            await bob.SendMessageAsync(Alice, "the question");
            await console.ShowsAsync("the question");

            const String none = "  (in the clear: no OMEMO device there";

            await console.TypeAsync("/to bob@localhost",               "Chatting with: bob@localhost");
            await console.TypeAsync("a typed line",                    $"Sent to bob@localhost{none}");
            await console.TypeAsync("/re the answer",                  $"Answered to bob@localhost{none}");
            await console.TypeAsync("/unsay",                          "Taken back (msg-");

            await EnterRoomAsync(console);
            await console.TypeAsync($"/msg {Room}/bob to one",         "  (in the clear: one occupant of a room");

            await console.TypeAsync("/quit");
            await console.ExitsAsync();

            var all = sent.Where(message => message.To.StartsWith("bob@") || message.To.StartsWith(Room)).ToArray();

            Assert.That(all, Has.Length.EqualTo(4));

            Assert.Multiple(() =>
            {
                Assert.That(all[0].Text,                     Is.EqualTo("a typed line"));
                Assert.That(all[1].Text,                     Does.EndWith("the answer"));
                Assert.That(all[2].Text,                     Is.EqualTo($"took back {all[1].Id}"));
                Assert.That((all[3].To, all[3].Text),        Is.EqualTo(($"{Room}/bob", "to one")));
                Assert.That(console.LogOf("bob@localhost"),  Has.None.Contains("encrypted"));
            });

        }

        #endregion

        #region WhoHadOMEMO_IsNotWrittenToInTheClearUnasked()

        /// <summary>
        /// Whose devices are gone all of a sudden, or none of whose is trusted, is
        /// not written to in the clear instead - until somebody says so.
        /// </summary>
        [Test]
        public async Task WhoHadOMEMO_IsNotWrittenToInTheClearUnasked()
        {

            await using var bob     = await BobAsync();
            Assert.That(await bob.EnableOmemoAsync(new OmemoMemoryStore()), Is.True);

            var device = bob.Omemo!.Identity.DeviceId;
            var sent   = WhatGoesOut();

            await using var before  = await AliceAsync();
            await before.TypeAsync("/omemo on",                               "[+] OMEMO on");
            await before.TypeAsync("/msg bob@localhost while it is there",    "Sent to bob@localhost  🔒");
            await before.TypeAsync($"/omemo distrust bob@localhost {device}", "Distrusted");
            await before.TypeAsync("/msg bob@localhost not trusted",          "Not sent: no device of bob@localhost could be given a key.");
            await before.ShowsAsync("/omemo off bob@localhost has lines go to them in the clear.");
            await before.TypeAsync("/quit");
            await before.ExitsAsync();

            await WaitForAsync(() => server.SessionsOf("alice@localhost").Count == 0);

            // Started again, so that the list is asked for and not remembered.
            Assert.That(await bob.Connection.PublishOmemoDeviceListAsync(new OmemoDeviceList([])), Is.True);

            await using var after   = await ConsoleProcess.LoggedInAsync(server, "alice", Beside: before);
            await after.ShowsAsync("[+] OMEMO on");

            await after.TypeAsync("/msg bob@localhost gone",              "Not sent: bob@localhost had OMEMO before");
            await after.TypeAsync("/omemo off bob@localhost",             "Lines to bob@localhost go in the clear");
            await after.TypeAsync("/msg bob@localhost as asked for",      "Sent to bob@localhost  (in the clear: as asked for");
            await after.TypeAsync("/omemo on bob@localhost",              "Lines to bob@localhost go encrypted");
            await after.TypeAsync("/msg bob@localhost gone again",        "Not sent: bob@localhost had OMEMO before");
            await after.TypeAsync("/quit");
            await after.ExitsAsync();

            var inTheClear = sent.Where (message => message.To.StartsWith("bob@") && message.Text.Length > 0).
                                  Select(message => message.Text);

            Assert.That(inTheClear, Has.One.EqualTo("as asked for").
                                    And.None.Contains("gone").
                                    And.None.Contains("trusted").
                                    And.None.Contains("while"));

            Assert.That(after.LogOf("bob@localhost"), Has.None.Contains("gone").And.None.Contains("not trusted"));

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
            await console.TypeAsync("/fix and an answer",                    "Corrected to bob@localhost  🔒");

            // Nobody left who could read it, so nothing goes - and nothing is
            // written down as if it had.
            await console.TypeAsync($"/omemo distrust bob@localhost {bob.Omemo!.Identity.DeviceId}", "Distrusted");
            await console.TypeAsync("/fix for nobody",                       "Not sent: no device of bob@localhost");
            await console.TypeAsync("/quit");
            await console.ExitsAsync();

            var log = console.LogOf("bob@localhost");

            Assert.Multiple(() =>
            {
                Assert.That(log, Has.One.Match("  >  me  a secret  \\[id [^,]+, encrypted\\]$"));
                Assert.That(log, Has.One.Match("  <  bob@localhost  one in return  \\[id [^,]+, encrypted\\]$"));
                Assert.That(log, Has.One.Match("  >  me  and the answer  \\[id [^,]+, answers [^,]+, encrypted\\]$"));
                Assert.That(log, Has.One.Match("  >  me  and an answer  \\[id [^,]+, corrects [^,]+, encrypted\\]$"));
                Assert.That(log, Has.None.Contains("for nobody"));
                Assert.That(Directory.GetFiles(AppContext.BaseDirectory, "omemo-*.json"), Is.Empty);
            });

            EveryReferenceLeadsToALine(log, 2);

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
                Assert.That(after.LogOf("bob@localhost"),     Has.One.Match("  <  bob@localhost  while away  \\[id [^,]+, encrypted, handed in late by localhost\\]$"));
                Assert.That(after.LogOf("carol@localhost"),   Has.One.Match("  <  carol@localhost  a first word  \\[id [^,]+, encrypted, handed in late by localhost\\]$"));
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
            await CameBackAsync("marker four");

            // Corrected and taken back: the first names it as it was sent, the
            // second as the room did.
            await console.TypeAsync("a slip",        "Sent to " + Room + "  🔒");
            await CameBackAsync("marker five");
            await console.TypeAsync("/fix a step",   "Corrected in " + Room);
            await CameBackAsync("marker six");
            await console.TypeAsync("/unsay",        "Taken back (room-6)  🔒");

            await console.TypeAsync("/quit");
            await console.ExitsAsync();

            Assert.That(console.LogOf(Room).Where(line => line.Contains("  >  ")).Select(line => WithoutIds(line[21..])),
                        Is.EqualTo(new[] {
                            ">  me  a secret  [id room-1, sent as msg, encrypted]",
                            ">  me  took back room-1  [retraction, encrypted]",
                            ">  me  another  [id room-3, sent as msg, encrypted]",
                            ">  me  took back room-3  [retraction, encrypted]",
                            ">  me  a slip  [id room-5, sent as msg, encrypted]",
                            ">  me  a step  [id room-6, sent as msg, corrects msg, encrypted]",
                            ">  me  took back room-6  [retraction, encrypted]"
                        }));

            EveryReferenceLeadsToALine(console.LogOf(Room), 4);

        }

        #endregion

        #region WhatARoomGivesNoName_IsInTheLogAllTheSame()

        /// <summary>
        /// Not every room names what is said in it. An encrypted line in one is
        /// written down as it was sent.
        /// </summary>
        [Test]
        public async Task WhatARoomGivesNoName_IsInTheLogAllTheSame()
        {

            await using var console  = await AliceAsync();
            await using var bob      = await BobAsync();

            Assert.That(await bob.EnableOmemoAsync(new OmemoMemoryStore()), Is.True);
            await console.TypeAsync("/omemo on", "[+] OMEMO on");

            await EnterRoomAsync(console, NamesItsOccupants: true);
            await console.TypeAsync("a secret",  "Sent to " + Room + "  🔒");

            await console.TypeAsync("/quit");
            await console.ExitsAsync();

            Assert.That(console.LogOf(Room).Select(line => WithoutIds(line[21..])),
                        Is.EqualTo(new[] { ">  me  a secret  [sent as msg, encrypted]" }));

        }

        #endregion

    }

}
