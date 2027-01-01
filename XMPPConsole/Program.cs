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
using System.Runtime.CompilerServices;
using System.Text.Json;

using Microsoft.Extensions.Logging;

using org.GraphDefined.Vanaheimr.Illias;
using org.GraphDefined.Vanaheimr.Hermod.HTTP;
using org.GraphDefined.Vanaheimr.Ratatoskr;
using org.GraphDefined.Vanaheimr.XMPPConsole.ChatLogs;
using org.GraphDefined.Vanaheimr.XMPPConsole.ConsoleUI;

#endregion

namespace org.GraphDefined.Vanaheimr.XMPPConsole
{

    /// <summary>
    /// Console front end for the <see cref="XMPPClient"/>.
    ///
    /// This class holds nothing but user interface: command line parsing,
    /// command dispatch and presentation. The whole session logic (chat
    /// partners, contact requests, composite operations) lies in the
    /// <see cref="XMPPClient"/>.
    /// </summary>
    class Program
    {

        #region Data

        private static XMPPClient? _client;
        /// <summary>
        /// The shared output: events, system notices and the log all go through
        /// the same lock and leave the input line whole.
        /// </summary>
        private static ConsoleOutput? _output;

        /// <summary>
        /// The line being typed - or null where nobody is typing, because the
        /// input or the output is redirected.
        /// </summary>
        private static LineEditor? _editor;

        /// <summary>
        /// A question that is waiting for its answer. As long as it does, it stands
        /// where the prompt otherwise would.
        /// </summary>
        private static volatile string? _question;

        /// <summary>
        /// What this program tells whoever started it: 0 when it ran and was ended,
        /// 1 when it never got as far as a session.
        /// </summary>
        private static int _exitCode;

        /// <summary>
        /// What is said about the connection. There before the first word about it.
        /// </summary>
        private static ConnectionNotes? _connectionNotes;

        private static bool _showRawXml;
        private static volatile bool _running = true;

        /// <summary>
        /// Writes the conversations to disk, or null when --chatlogs was not
        /// given. Null is the normal case and every call site checks it.
        /// </summary>
        private static ChatLogWriter? _chatLog;

        /// <summary>
        /// Fetches shared files, or null unless --storeChatMedia was given as
        /// well. Without it a link is recorded in the log and left alone.
        /// </summary>
        private static MediaStore? _mediaStore;

        /// <summary>
        /// What was said in a room in the clear and has not come back from it yet,
        /// files included. It is logged when it does.
        /// </summary>
        private static readonly RoomEchoes _roomEchoes = new();

        /// <summary>
        /// XEP-0308: the id the last line to each recipient was sent under, which is
        /// what a correction of it names.
        /// </summary>
        /// <remarks>
        /// The client knows it and does not say it. For the log it is kept here once
        /// more, under the same rule: per person, except that in a room everybody
        /// and each occupant alone are recipients of their own. A correction is
        /// never noted - the next one names the original again.
        /// </remarks>
        private static readonly Dictionary<JID, String> _lastSentAs = [];

        /// <summary>
        /// XEP-0461: the last message that came from each conversation partner -
        /// the one <c>/re</c> answers.
        /// </summary>
        /// <remarks>
        /// Per partner and not one for everything, because the answer has to go to
        /// whoever is being answered. One entry per conversation is the whole
        /// price, and a console that is running for a week has a few dozen of them.
        /// </remarks>
        private static readonly Dictionary<String, XMPPMessage> _lastFrom = [];

        /// <summary>
        /// XEP-0384: the messages that arrived encrypted - so that an answer to one
        /// of them does not carry it back out in the clear as its quotation.
        /// </summary>
        /// <remarks>
        /// <b>By the instance and not by what it says.</b> The client hands one and
        /// the same message to OnEncryptedMessage first and to OnMessage after it,
        /// and the second is what files it under <see cref="_lastFrom"/>. Weak,
        /// because nothing here needs to keep a message alive for the sake of a
        /// mark on it.
        /// </remarks>
        private static readonly ConditionalWeakTable<XMPPMessage, OmemoDecrypted> _arrivedEncrypted = new ();

        /// <summary>
        /// XEP-0045, section 8.6: voice requests that have arrived and not been
        /// answered.
        /// </summary>
        /// <remarks>
        /// The whole request is kept and not a note about it, because the answer
        /// is the same form sent back - and a moderator is rarely at the keyboard
        /// at the moment somebody asks.
        /// </remarks>
        private static readonly Dictionary<String, MucVoiceRequest> _voiceRequests = [];

        /// <summary>
        /// XEP-0424: the last line this console said in each conversation, by the
        /// name it can be taken back under.
        /// </summary>
        /// <remarks>
        /// <b>Not the id that was sent.</b> In a room the name is the one the room
        /// gave, which arrives only when the room hands our own line back to us -
        /// so the entry for a room is written by the reflection and not by the
        /// send. Outside a room there is no reflection and the sent id is the
        /// name, so that entry is written where the sending happens - see
        /// <see cref="NoteOwnLine"/>.
        ///
        /// <b>One occupant of a room is a conversation of their own</b>, under
        /// their full address. Under the bare one, which is the room's, a word said
        /// to one of them was taken back in front of everybody.
        ///
        /// <b>An encrypted line in a room comes back unreadable</b>, and the
        /// library drops it - so its entry is written from OnOwnRoomLineNamed,
        /// which carries the room's name for it. Without that the entry went on
        /// naming the plain line said before, and /unsay took back that one.
        ///
        /// <b>Encrypted</b> says how it went out, and so how it is taken back: a
        /// plain retraction names the line beside the encryption, and tells
        /// everybody watching that its author wanted it gone.
        ///
        /// Concurrent, because the entries come from two sides: from the input for
        /// what was sent, and from the receiving thread for what a room handed back.
        /// </remarks>
        private static readonly ConcurrentDictionary<String, (String Id, MessageType Type, Boolean Encrypted)> _lastOwn = [];

        /// <summary>
        /// XEP-0384: tells our encrypted lines coming back out of a room from the
        /// retractions coming back the same way, and has the lines logged under the
        /// name the room gave them.
        /// </summary>
        private static readonly EncryptedRoomLines _encryptedRoomLines
            = new ((room, named) => _lastOwn[room] = (named, MessageType.GroupChat, true));

        /// <summary>
        /// XEP-0384: whether a line to one person goes encrypted.
        /// </summary>
        private static readonly LinesToOnePerson _linesToOnePerson
            = new (person => _client?.Omemo?.KnownDevices().
                                             Any(device => JID.TryParse(device.BareJid) == person) == true);

        /// <summary>
        /// The rooms to go back into after an outage.
        /// </summary>
        private static readonly RoomsToReturnTo _roomsToReturnTo
            = new (EnterAgainAsync,
                   room => _client?.Room(room) is { State: not MucRoomState.Joining },
                   (_, what) => WriteWarning(what));

        /// <summary>
        /// The rooms that have a subject, as far as we were told.
        /// </summary>
        private static readonly ConcurrentDictionary<JID, String> _roomSubjects = [];

        /// <summary>
        /// Ends with the connection that stands, or stood last.
        /// </summary>
        private static CancellationToken _thisConnection;

        /// <summary>
        /// What was said in the rooms so far, which a room repeats to whoever comes
        /// back.
        /// </summary>
        private static readonly RoomLinesSeen _roomLinesSeen = new();

        /// <summary>
        /// XEP-0384: the keys of this account, once they have been opened - and
        /// what keeps a second console from opening them too.
        /// </summary>
        private static OmemoFileStore? _omemoStore;
        private static IDisposable?    _omemoClaim;

        private static readonly Lock _voiceLock = new ();

        /// <summary>
        /// XEP-0045: invitations that have arrived and not been answered.
        /// </summary>
        /// <remarks>
        /// Kept because a refusal has to be addressed to whoever asked, and by the
        /// time somebody types <c>/decline</c> the stanza that said so is long
        /// gone. Keyed by the room, because that is what a person will name.
        /// </remarks>
        private static readonly Dictionary<String, MucInvitation> _invitations = [];

        #endregion

        static async Task<int> Main(string[] args)
        {

            Console.OutputEncoding = System.Text.Encoding.UTF8;
            Console.Title = "XMPPConsole";

            PrintHeader();

            var options = ParseArguments(args);
            if (options is null)
                return _exitCode;

            var (jid, password, wsUri1, verbose, chatLogs, storeChatMedia, _, sasl, trustAnnouncement, keepReconnecting) = options.Value;
            URL? wsUri = wsUri1.IsNotNullOrEmpty() ? URL.Parse(wsUri1) : null;

            if (string.IsNullOrEmpty(jid) || string.IsNullOrEmpty(password))
            {
                Console.WriteLine("Error: JID and password required");
                return 1;
            }

            // Everything that goes to the console goes through the same door - the
            // log as well. An AddSimpleConsole would write into the middle of the
            // half-typed input line and leave the user without a prompt (see
            // ConsoleOutput).
            //
            // The line being typed belongs to this program where there is somebody
            // typing it, because only then can it be drawn back after an output.
            // Behind a pipe there is no line to keep, and no key to be read either.
            if (!Console.IsInputRedirected && !Console.IsOutputRedirected)
                _editor = new LineEditor();

            _output = new ConsoleOutput(BuildPrompt, editor: _editor);

            // The chat log is set up before the connection, so that the first
            // presence arriving during login already has somewhere to go.
            if (!string.IsNullOrWhiteSpace(chatLogs))
            {

                _chatLog = new ChatLogWriter(chatLogs, WriteWarning);

                if (storeChatMedia)
                    _mediaStore = new MediaStore(chatLogs);

                WriteSystemMessage($"📓 Chat log: {_chatLog.Root}" +
                                   (storeChatMedia
                                        ? "  (files are fetched into <jid>/media/)"
                                        : "  (files are noted, not fetched - see --storeChatMedia)"));

            }

            using var loggerFactory = Microsoft.Extensions.Logging.LoggerFactory.Create(builder =>
            {
                builder.AddProvider(
                    new ConsoleOutputLoggerProvider(
                        _output,
                        verbose ? LogLevel.Trace : LogLevel.Information));

                builder.SetMinimumLevel(verbose ? LogLevel.Trace : LogLevel.Information);
            });

            using var cts = new CancellationTokenSource();
            Console.CancelKeyPress += (_, e) =>
            {
                e.Cancel = true;
                _running = false;
                cts.Cancel();
            };

            try
            {
                // The parse is here and no longer inside the client, and this is
                // the one place in the whole tree where that boundary is a person:
                // whatever came off the command line or out of the prompt below is
                // text until it has been through RFC 7622. It stands inside the
                // try, so a typo comes out as the same one-line "[!] Error: …" as
                // an address that names no account - which is what somebody who
                // mistyped their own JID should get, and not a stack trace.
                _client = new XMPPClient(JID.Parse(jid), password, wsUri, loggerFactory);

                // Before ConnectAsync, and that is not a detail of order: the bound
                // is examined before the first <auth/> leaves the house, because
                // with PLAIN the password already stands in that frame. A name this
                // ranking does not know throws here - deliberately, since a typo
                // would otherwise demand nothing at all, which is exactly what
                // whoever wrote it wanted to rule out.
                _client.Connection.MinimumSaslMechanism = sasl;

                // Only ever loosens, and only the XEP-0474 check. It cannot make a
                // login count as verified - the connection still reports Mismatch
                // afterwards and logs a warning on every one it lets through.
                if (trustAnnouncement)
                    _client.Connection.RefuseOnAnnouncementMismatch = false;

                // Only for a connection that stood. The first one keeps its five
                // attempts: a wrong address does not get right by being asked again.
                _client.Connection.KeepReconnecting = keepReconnecting;

                _connectionNotes = new ConnectionNotes(_client.Connection.MaxReconnectAttempts,
                                                       keepReconnecting);

                WireUpUserInterface(_client);

                // XEP-0384: before connecting. What was sent encrypted while nobody
                // was here is delivered while the connection is being set up, and
                // only once - so /omemo on came too late for every one of them.
                var hasKeys = OmemoStorePath.Exists(_client.BareJid.ToString(),
                                                    OmemoStorePath.DataDirectory(),
                                                    AppContext.BaseDirectory) &&
                              OpenOmemoStore(_client);

                if (hasKeys)
                    _client.UseOmemo(_omemoStore!);

                await _client.ConnectAsync(cts.Token);

                PrintHelp();

                if (hasKeys)
                    await AnnounceOmemoAsync(_client, cts.Token);

                await ProcessConsoleInputAsync(cts.Token);
            }
            catch (OperationCanceledException)
            {
                Console.WriteLine("\n[*] Ended.");
            }
            catch (SaslDowngradeException ex)
            {

                _exitCode = 1;
                Console.WriteLine($"\n[!] Error: {ex.Message}");

                // The refusal without this line is a dead end: it names the demand
                // and stops, and --sasl - which exists for exactly this moment -
                // stands only in --help, where nobody is looking once the program
                // has already started. Reported by somebody whose ejabberd
                // announced PLAIN and SCRAM-SHA-1, which is what a stock one does.
                //
                // Three causes, and only one of them is answered by lowering the
                // demand. Saying "--sasl" to the other two would be talking the
                // user out of the warning they were just given.
                switch (ex.Cause)
                {

                    case SaslDowngradeCause.BelowConfiguredMinimum:
                        Console.WriteLine(
                            $"    If {ex.Offered} is really all your server offers, say so:\n" +
                            $"    --sasl {ex.Offered}");
                        break;

                    case SaslDowngradeCause.BelowPinnedMechanism:
                        Console.WriteLine(
                            $"    This server logged in with {ex.Demanded} before. A server does not\n" +
                            $"    lose a mechanism by itself - treat this as a man in the middle until\n" +
                            $"    you know otherwise, and check the server rather than lowering the bar.");
                        break;

                    // Deliberately not "you are being attacked". Two things produce
                    // this and they are indistinguishable from here: somebody in
                    // between shortened the announcement, or the server implements
                    // a later revision of XEP-0474 - which is Experimental at 0.5.0
                    // - than this client does. Asserting the first would be the
                    // same mistake as the SASL floor message that started all this:
                    // confident, actionable and sometimes flatly wrong.
                    case SaslDowngradeCause.ForgedAnnouncement:
                        Console.WriteLine(
                            $"    Either something in between changed the mechanism list in flight,\n" +
                            $"    or this server implements a later revision of XEP-0474 than this\n" +
                            $"    client. From here the two look the same.\n" +
                            $"    On a network you do not trust, stop. If you have established that\n" +
                            $"    it is a version difference: --trust-announcement");
                        break;

                }

            }
            catch (Exception ex)
            {
                _exitCode = 1;
                Console.WriteLine($"\n[!] Error: {ex.Message}");
                if (ex.InnerException != null)
                    Console.WriteLine($"    Inner: {ex.InnerException.Message}");
            }
            finally
            {
                if (_client != null)
                    await _client.DisposeAsync();

                _omemoClaim?.Dispose();

                LogConnection(_connectionNotes?.CalledOff());
                LogWhatNeverCameBack();
            }

            return _exitCode;

        }

        #region Wiring up the display

        private static void WireUpUserInterface(XMPPClient client)
        {

            // The handlers stay as they are: writing a line to a console is
            // synchronous, and dressing it up as a Task would say otherwise. What
            // the events now demand is a Task, so the adaptation happens here - in
            // one place, where it can be seen - instead of turning ten display
            // routines into something they are not.
            client.OnMessage                   += (timestamp, sender, message,     ct) => { HandleMessage    (message);     return Task.CompletedTask; };

            // XEP-0384: which of those arrived encrypted. Raised before OnMessage
            // and with the same message, so the mark is there by the time
            // HandleMessage files it for /re.
            client.OnEncryptedMessage          += (timestamp, sender, message, omemo, ct) => { _arrivedEncrypted.AddOrUpdate(message, omemo); return Task.CompletedTask; };

            // XEP-0424 with XEP-0384: our own encrypted line came back out of a
            // room. Unreadable, so it never reaches HandleMessage - but the name
            // the room gave it does, and it is the one /unsay has to use.
            client.OnOwnRoomLineNamed          += (timestamp, sender, from, sentAs, named, ct) => { _encryptedRoomLines.CameBack(from.Bare.ToString(), sentAs, named); return Task.CompletedTask; };

            // XEP-0045: what happens in a room. Dimmed, because none of it is
            // somebody saying something - and left out entirely would make a room
            // a list of messages from names that appear from nowhere.
            client.OnOccupantJoined            += (timestamp, sender, room, occupant, why, ct) => { RoomNote(room, $"{occupant.Nick} is here"); return Task.CompletedTask; };
            client.OnOccupantLeft              += (timestamp, sender, room, occupant, why, ct) => { RoomNote(room, $"{occupant.Nick} has gone"); return Task.CompletedTask; };
            client.OnOccupantRenamed           += (timestamp, sender, room, oldNick, newNick, isSelf, ct) => { if (isSelf) NoteRoom(room); RoomNote(room, $"{oldNick} is now {newNick}"); return Task.CompletedTask; };
            client.OnRoomJoined                += (timestamp, sender, room,            ct) => { NoteRoom(room); return Task.CompletedTask; };
            client.OnRoomSubject               += (timestamp, sender, room, subject, by, ct) => { HandleRoomSubject(room, subject); return Task.CompletedTask; };
            client.OnRoomLeft                  += (timestamp, sender, room, why,      ct) => { HandleRoomLeft(room, why); return Task.CompletedTask; };

            // XEP-0045, section 7.8: the only thing a room says about a room one is
            // not in - and therefore the only way to learn that a room exists at
            // all. An interface that does not show it drops the invitation without
            // anything looking wrong.
            client.OnRoomInvitation            += (timestamp, sender, invitation, ct) => { HandleInvitation(invitation); return Task.CompletedTask; };
            client.OnInvitationDeclined        += (timestamp, sender, declined,   ct) => { HandleDecline(declined);      return Task.CompletedTask; };
            client.OnInvitationRefused         += (timestamp, sender, refusal,    ct) => { HandleInviteRefused(refusal); return Task.CompletedTask; };
            client.OnRoomDestroyed             += (timestamp, sender, destroyed,  ct) => { HandleRoomDestroyed(destroyed); return Task.CompletedTask; };
            client.OnVoiceRequested            += (timestamp, sender, request,    ct) => { HandleVoiceRequested(request);  return Task.CompletedTask; };
            client.OnCarbonMessage             += (timestamp, sender, carbon,      ct) => { HandleCarbon     (carbon);      return Task.CompletedTask; };
            client.Connection.OnAvatarChanged  += (timestamp, sender, jid, infos, ct) => { HandleAvatarChanged(jid, infos); return Task.CompletedTask; };
            client.OnChatState                 += (timestamp, sender, from, state, ct) => { HandleChatState  (from, state); return Task.CompletedTask; };
            client.OnChatMarker                += (timestamp, sender, marker,      ct) => { HandleChatMarker (marker);      return Task.CompletedTask; };
            client.OnReceiptReceived           += (timestamp, sender, from, id,    ct) => { HandleReceipt    (from, id);    return Task.CompletedTask; };
            client.OnPresenceChanged           += (timestamp, sender, from, type,  ct) => { HandlePresence   (from, type);  return Task.CompletedTask; };
            client.OnPubSubEvent               += (timestamp, sender, pubSubEvent, ct) => { HandlePubSubEvent(pubSubEvent); return Task.CompletedTask; };
            client.OnPubSubSubscriptionRequest += (timestamp, sender, application, ct) => { HandlePubSubRequest(application); return Task.CompletedTask; };
            client.OnOmemoIdentityChanged      += (timestamp, sender, change,      ct) => { HandleIdentityChanged(change);  return Task.CompletedTask; };
            client.OnError                     += (timestamp, sender, error,       ct) => { HandleError      (error);       return Task.CompletedTask; };
            client.OnRawXml                    += (timestamp, sender, xml,         ct) => { HandleRawXml     (xml);         return Task.CompletedTask; };

            client.OnSpoofingAttempt   += (timestamp, sender, msg, ct) => { WriteWarning($"⚠️ SPOOFING: {msg}"); return Task.CompletedTask; };

            client.OnStateChanged += (timestamp, sender, oldState, newState, ct) =>
            {

                var (onScreen, inTheLog) = _connectionNotes!.Changed(oldState, newState, DateTime.Now);

                if (onScreen is not null)
                    WriteSystemMessage(onScreen);

                // More than what is worth a line on screen. A gap in a chat log is
                // a question later - was nothing said, or was nobody connected? -
                // and this is the only place that answers it.
                LogConnection(inTheLog);

                // Read off while it can be: a new stream has a new list of rooms,
                // and that one is empty.
                if (oldState == ConnectionState.Connected)
                    foreach (var room in client.Rooms.Values.Where(room => room.State != MucRoomState.Joining))
                    {
                        NoteRoom(room);
                        _roomsToReturnTo.Lost(room.Address, DateTime.Now);
                    }

                // Beside this and not in it: a room answers over the connection that
                // is just being reported.
                if (newState == ConnectionState.Connected)
                {
                    _thisConnection = ct;
                    _ = _roomsToReturnTo.ReturnAsync(ct);
                }

                return Task.CompletedTask;

            };

            client.OnCapsDiscovered += (timestamp, sender, from, info, ct) =>
            {
                if (_showRawXml)
                    WriteSystemMessage($"[Caps] {from}: {string.Join(", ", info.Identities)}");

                return Task.CompletedTask;

            };

            // These carry a JID, so they go to that conversation rather than to the
            // session log: whoever reads one contact's file wants to see there that
            // the contact was added, asked to be, or went away.
            client.OnRosterItemAdded += (timestamp, sender, item, ct) =>
            {
                WriteSystemMessage($"Contact added: {DisplayText.Line(item.DisplayName)}");
                _chatLog?.System(DateTime.Now, $"contact added: {item.DisplayName}", JID.BareTextOf(item.Jid.ToString()));

                return Task.CompletedTask;

            };

            client.OnRosterItemRemoved += (timestamp, sender, jid, ct) =>
            {
                WriteSystemMessage($"Contact removed: {jid}");
                _chatLog?.System(DateTime.Now, "contact removed", JID.BareTextOf(jid.ToString()));

                return Task.CompletedTask;

            };

            client.OnSubscriptionRequest += (timestamp, sender, from, status, ct) =>
            {
                WriteSystemMessage($"📩 Contact request from {from}: {DisplayText.Line(status)}");
                WriteSystemMessage($"   Use /accept {from} or /deny {from}");
                _chatLog?.System(DateTime.Now, $"contact request: {status}", JID.BareTextOf(from.ToString()));

                return Task.CompletedTask;

            };

        }

        #endregion

        #region The chat log

        /// <summary>
        /// Writes a message to the chat log and looks at what it links to.
        /// </summary>
        /// <param name="PeerJID">
        /// Always the far end, in both directions: a conversation belongs in one
        /// file, and a file named after ourselves would hold every conversation at
        /// once.
        /// </param>
        private static void LogMessage(String       PeerJID,
                                       DateTime     When,
                                       ChatLogKind  Kind,
                                       String       Actor,
                                       String?      Body,
                                       String?      Note = null)
        {

            var log = _chatLog;

            if (log is null)
                return;

            log.Message(PeerJID, When, Kind, Actor, Body, Note);

            LogMediaLinks(PeerJID, Body);

        }


        /// <summary>
        /// Writes down something said from here.
        /// </summary>
        /// <remarks>
        /// <b>Every command that says something calls this.</b> Only a typed line
        /// and <c>/msg</c> used to, so the log held the question and not the answer
        /// given with <c>/re</c> - and everything encrypted looked like a monologue
        /// of the far side.
        /// </remarks>
        private static void LogOwn(JID Peer, String Body, String? Note)
            => LogMessage(Peer.Bare.ToString(), DateTime.Now, ChatLogKind.Outgoing, "me", Body, Note);


        /// <summary>
        /// How an encrypted line in a room is written down, once the room has said
        /// what it calls it - see <see cref="EncryptedRoomLines"/>.
        /// </summary>
        private static Action<String, String?> LogOnceNamed(JID Room, String Body, String? Note = null)
        {

            var when = DateTime.Now;

            return (sentAs, named) => LogMessage(Room.Bare.ToString(), when, ChatLogKind.Outgoing, "me", Body,
                                                 ChatLogNotes.Of(named, sentAs, Note, "encrypted"));

        }


        /// <summary>
        /// Notes what a correction and a retraction will name. <b>Everything that
        /// was said comes through here</b>, a file included, and a correction does
        /// not: whatever does not, leaves /unsay taking back the line before it.
        /// </summary>
        private static void NoteOwnLine(JID To, String? SentAs, Boolean Encrypted = false)
        {

            if (SentAs is null)
                return;

            _lastSentAs[RecipientOf(To)] = SentAs;

            // To everybody in a room: under the name the room gives it, and that
            // comes back with the line.
            if (EverybodyInRoom(To) is null)
                _lastOwn[RecipientOf(To).ToString()] = (SentAs, MessageType.Chat, Encrypted);

        }

        /// <summary>
        /// What a correction sent there now is one of.
        /// </summary>
        private static String CorrectsWhat(JID? To)
            => To is JID to && _lastSentAs.TryGetValue(RecipientOf(to), out var sentAs)
                   ? $"corrects {ChatLogNotes.Quoted(sentAs)}"
                   : "correction";

        /// <summary>
        /// Who that is: a person whichever device they are at, a room, or one
        /// occupant of it.
        /// </summary>
        private static JID RecipientOf(JID To)
            => _client?.Room(To.Bare) is null
                   ? To.Bare
                   : To;

        /// <summary>
        /// The note of a line said to one occupant of a room - which lies in the
        /// file of the room, among what was said to everybody.
        /// </summary>
        private static String? PrivatelyTo(JID To)
            => To.Resourcepart is not null && _client?.Room(To.Bare) is not null
                   ? $"privately to {To.Resourcepart}"
                   : null;


        /// <summary>
        /// Sends something and, when it goes into a room in the clear, leaves it to
        /// the room to have it logged - see <see cref="RoomEchoes"/>.
        /// </summary>
        /// <param name="Room">The room, or null when it does not go to one.</param>
        /// <param name="Text">What the room will hand back - or what is to be said about a file.</param>
        /// <param name="SentAs">
        /// The id it went out under in the clear, or null when it did not. An
        /// encrypted line comes back too, but unreadable, so that one goes through
        /// <see cref="EncryptedRoomLines"/>.
        /// </param>
        private static async Task<T> ThroughRoomAsync<T>(JID?              Room,
                                                         String            Text,
                                                         String?           Note,
                                                         Func<Task<T>>     Send,
                                                         Func<T, String?>  SentAs,
                                                         Boolean           IsFile = false)
        {

            if (Room is not JID room)
                return await Send();

            var line = _roomEchoes.Expect(room.Bare.ToString(), Text, Note, IsFile);

            try
            {
                var result = await Send();
                line.SentAs = SentAs(result);
                return result;
            }
            finally
            {
                if (line.SentAs is null)
                    _roomEchoes.Forget(line);
            }

        }

        /// <summary>
        /// At the end of the session: what a room was sent and never handed back.
        /// Refused, or the end came first - from here the two look the same.
        /// </summary>
        private static void LogWhatNeverCameBack()
        {

            // Nothing about being confirmed: a room without names for its lines
            // hands an encrypted one back and it is not noticed here.
            _encryptedRoomLines.WriteDownTheRest();

            const String missing = "not confirmed by the room";

            foreach (var line in _roomEchoes.TakeMissing())
            {

                var note = line.Note == Retraction
                               ? ChatLogNotes.Join(line.Note, missing)
                               : ChatLogNotes.Of(null, line.SentAs, line.Note, missing);

                if (line.IsFile)
                    _chatLog?.Media  (line.Room, line.When, line.Text, note);
                else
                    _chatLog?.Message(line.Room, line.When, ChatLogKind.Outgoing, "me", line.Text, note);

            }

        }

        /// <summary>
        /// The note of a retraction. It has no id beside it: nothing ever refers to
        /// one.
        /// </summary>
        private const String Retraction = "retraction";

        /// <summary>
        /// How a retraction stands in the log. The words that travel with it are
        /// for clients which do not know the extension, and nobody wrote them.
        /// </summary>
        private static String TookBack(String? Id)
            => $"took back {ChatLogNotes.Quoted(Id)}";


        /// <summary>
        /// Notes every shared file of a message - and fetches it if that was
        /// asked for.
        /// </summary>
        /// <remarks>
        /// The download runs beside this and not in it. Whoever holds up this
        /// method holds up the handler that called it, and that one is on the way
        /// of the incoming stanzas: a slow storage host would otherwise stop the
        /// conversation while a video is being fetched.
        ///
        /// What that costs is the order: two files arriving shortly after one
        /// another may be recorded in the order they finished, not the order they
        /// were sent. Each line carries its own time, so nothing is lost - it is
        /// the reading of the file that has to allow for it.
        /// </remarks>
        private static void LogMediaLinks(String PeerJID, String? Body)
        {

            var log = _chatLog;

            if (log is null)
                return;

            var links = MediaLinks.Detect(Body);

            if (links.Count == 0)
                return;

            var store = _mediaStore;

            foreach (var link in links)
            {

                if (store is null)
                {
                    log.Media(PeerJID, DateTime.Now, $"not fetched (no --storeChatMedia): {link.AbsoluteUri}");
                    continue;
                }

                var url = link;

                _ = Task.Run(async () => {

                    var receivedAt  = DateTime.Now;
                    var outcome     = await store.FetchAsync(PeerJID, url, receivedAt);

                    log.Media(PeerJID, DateTime.Now, $"{outcome}  <- {url.AbsoluteUri}");

                });

            }

        }


        #endregion

        #region Command line parsing

        private static (string jid, string password, string? wsUri, bool verbose,
                        string? chatLogs, bool storeChatMedia, bool insecure,
                        string sasl, bool trustAnnouncement, bool keepReconnecting)? ParseArguments(string[] args)
        {

            string? jid = null;
            string? password = null;
            string? wsUri = null;
            var verbose = false;
            string? chatLogs = null;
            var storeChatMedia = false;
            var insecure = false;

            // The lower bound this console demands of the SASL announcement. Set,
            // not left open: without it the very first login follows whatever the
            // server offers, and the announcement is the one part of the handshake
            // nobody signs. The pinning in Ratatoskr closes every login after the
            // first - this closes the first.
            //
            // SCRAM-SHA-256 and not SCRAM-SHA-1, and this said something false
            // until a real server disproved it. It claimed that "everything this
            // console is pointed at offers it: Prosody, ejabberd, and the
            // XMPPServer that comes with Ratatoskr". Only the third was ever true.
            // A stock ejabberd 23.01 with auth_password_format: scram announces
            //
            //     <mechanism>PLAIN</mechanism><mechanism>SCRAM-SHA-1</mechanism>
            //
            // because SCRAM key material is derived through one hash and stored,
            // so a server can only offer the variants it has material for.
            // auth_scram_hash defaults to sha, and moving it to sha256 invalidates
            // every stored password. Prosody's internal_hashed is the same story.
            // The claim was generalised from the one server the test suite talks
            // to, which is our own.
            //
            // The value stays anyway, and that is a decision rather than inertia.
            // The one server this was measured against went to SCRAM-SHA-256 and
            // dropped PLAIN rather than stay as it was - a strict default found a
            // weaker configuration and it got fixed, which is what a strict default
            // is for. What was actually wrong was that the refusal named no way
            // out; it does now, in the catch above. Whoever cannot change their
            // server - hosted, corporate, somebody else's - says --sasl SCRAM-SHA-1
            // and is in.
            var sasl = "SCRAM-SHA-256";

            // XEP-0474 is Experimental at 0.5.0, and the check on it is
            // fail-closed. If a later revision changes how the announcement is
            // hashed, a server on that revision produces an <h> this client does
            // not expect - and from here that is indistinguishable from somebody
            // shortening the list in flight. This is the way through for whoever
            // has worked out which of the two it is; it does not make the login
            // count as verified, and every one it lets through is logged as a
            // warning.
            var trustAnnouncement = false;

            // Off, because somebody sits in front of a console and is told when it
            // gives up. Left running by itself it has nobody to tell.
            var keepReconnecting = false;

            for (int i = 0; i < args.Length; i++)
            {

                // --chatlogs=path as well as --chatlogs path. The first is how it
                // was asked for, the second is how every other option here works,
                // and a program that accepts only one of the two is a program one
                // has to remember something about.
                var argument = args[i];
                string? inlineValue = null;

                var equals = argument.IndexOf('=');
                if (equals > 0 && argument.StartsWith("--"))
                {
                    inlineValue = argument[(equals + 1)..];
                    argument    = argument[..equals];
                }

                switch (argument)
                {
                    case "-j" or "--jid" when inlineValue is not null || i + 1 < args.Length:
                        jid = inlineValue ?? args[++i];
                        break;
                    case "-p" or "--password" when inlineValue is not null || i + 1 < args.Length:
                        password = inlineValue ?? args[++i];
                        break;
                    case "-w" or "--ws" or "--websocket" when inlineValue is not null || i + 1 < args.Length:
                        wsUri = inlineValue ?? args[++i];
                        break;
                    case "--chatlogs" when inlineValue is not null || i + 1 < args.Length:
                        chatLogs = inlineValue ?? args[++i];
                        break;
                    case "--storeChatMedia" or "--storechatmedia":
                        storeChatMedia = true;
                        break;
                    case "--insecure":
                        insecure = true;
                        break;
                    case "--trust-announcement":
                        trustAnnouncement = true;
                        break;
                    case "--keep-reconnecting":
                        keepReconnecting = true;
                        break;
                    case "--sasl" when inlineValue is not null || i + 1 < args.Length:
                        sasl = inlineValue ?? args[++i];
                        break;
                    case "-v" or "--verbose":
                        verbose = true;
                        break;
                    case "-h" or "--help":
                        PrintUsage();
                        return null;
                }
            }

            // Saying where the files should go without saying that chats are kept
            // at all is not a smaller wish, it is two halves of one that cannot
            // work. Better to say so than to run and write nothing.
            if (storeChatMedia && string.IsNullOrWhiteSpace(chatLogs))
            {
                Console.WriteLine("Error: --storeChatMedia needs --chatlogs <directory>; " +
                                  "the files are stored beside the conversation they belong to.");
                _exitCode = 1;
                return null;
            }

            if (string.IsNullOrEmpty(jid))
            {
                Console.Write("JID (user@domain): ");
                jid = Console.ReadLine()?.Trim() ?? "";
            }

            if (string.IsNullOrEmpty(password))
            {
                Console.Write("Password: ");
                password = ReadPassword();
                Console.WriteLine();
            }

            if (string.IsNullOrEmpty(wsUri))
            {
                Console.Write("WebSocket URI (Enter: host-meta of the domain, otherwise wss://{domain}:5443/ws): ");
                var input = Console.ReadLine()?.Trim();
                if (!string.IsNullOrEmpty(input))
                    wsUri = input;
            }

            // Behind the prompt and not at -w, because both roads end here. An
            // address typed in by hand is no safer than one on the command line,
            // and the one that gets typed is the one somebody is improvising.
            if (EndpointPolicy.Refuse(wsUri, insecure) is string objection)
            {
                Console.WriteLine($"Error: {objection}");
                _exitCode = 1;
                return null;
            }

            if (insecure && wsUri is not null &&
                wsUri.TrimStart().StartsWith("ws://", StringComparison.OrdinalIgnoreCase))
            {
                Console.WriteLine("Warning: --insecure - the login travels readable over ws://, and " +
                                  "whoever sits on the way decides which SASL mechanism is on offer.");
            }

            return (jid, password, wsUri, verbose, chatLogs, storeChatMedia, insecure, sasl, trustAnnouncement, keepReconnecting);

        }

        private static string ReadPassword()
        {

            // Without a keyboard there are no keys to read and nothing to hide:
            // whoever pipes a password in has it in their hand already.
            if (Console.IsInputRedirected)
                return Console.ReadLine() ?? "";

            var password = new System.Text.StringBuilder();

            while (true)
            {
                var key = Console.ReadKey(intercept: true);

                if (key.Key == ConsoleKey.Enter)
                    break;

                if (key.Key == ConsoleKey.Backspace && password.Length > 0)
                {
                    password.Remove(password.Length - 1, 1);
                    Console.Write("\b \b");
                }
                else if (!char.IsControl(key.KeyChar))
                {
                    password.Append(key.KeyChar);
                    Console.Write("*");
                }
            }

            return password.ToString();

        }

        #endregion

        #region Input loop and commands

        private static async Task ProcessConsoleInputAsync(CancellationToken ct)
        {

            while (_running && !ct.IsCancellationRequested)
            {

                string? input;
                try
                {
                    // WaitAsync, because a console read cannot be cancelled: Ctrl+C
                    // leaves it standing where it is and ends the program around it.
                    input = await Task.Run(() => ReadInputLine(), ct).WaitAsync(ct);
                }
                catch (OperationCanceledException)
                {
                    break;
                }

                // The end of the input and not an empty line. Taken for one it made
                // this a loop without an end, writing prompts as fast as it could.
                if (input is null)
                    break;

                input = input.Trim();

                if (input.Length == 0)
                    continue;

                // One line that fails costs that line and not the session. Until
                // now everything but a mistyped address went up to Main's last
                // catch, which disposes the client - so a word typed while the
                // connection was being rebuilt ended the program that was busy
                // rebuilding it.
                try
                {

                    if (NotInItsRoom(input) is RoomsToReturnTo.Visit outside)
                        Console.WriteLine(outside switch {

                                              { PutOut:  String what }
                                                  => $"[!] Not done, {what}. " +
                                                     $"/join {outside.Room} asks to be let in again, /part leaves it at that.",

                                              { GivenUp: String why }
                                                  => $"[!] Not done, this console did not get back into {outside.Room}: {why}. " +
                                                     $"/join {outside.Room} tries again, /part gives it up.",

                                              _   => $"[!] Not done, this console is not back in {outside.Room} yet. " +
                                                     $"/join {outside.Room} tries at once, /part gives it up."

                                          });

                    else if (input.StartsWith('/'))
                        await ProcessCommandAsync(input, ct);
                    else
                        await ProcessTypedLineAsync(input);

                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    break;
                }

                // RFC 7622 where a person types: an address that is not one is a
                // mistake to point out.
                catch (JidFormatException e)
                {
                    Console.WriteLine(String.IsNullOrEmpty(e.Jid)
                                          ? $"[!] Not an address: {e.Message}"
                                          : $"[!] '{e.Jid}' is not an address: {e.Message}");
                }

                catch (Exception e)
                {
                    Console.ResetColor();
                    Console.WriteLine(_client is { IsConnected: false }
                                          ? $"[!] Not done, there is no connection right now ({e.Message}). " +
                                             "/who shows the state, /reconnect connects again."
                                          : $"[!] Not done: {e.Message} ({e.GetType().Name})");
                }

            }

        }

        /// <summary>
        /// The room this line is for, when that is one we did not leave and are not
        /// in: not back yet after an outage, thrown out, or taken down. Or null when
        /// nothing speaks against it.
        /// </summary>
        /// <remarks>
        /// Outside of a room its address is one like any other: what was meant for
        /// everybody went to it as a word to nobody, and was reported and logged as
        /// said.
        /// </remarks>
        private static RoomsToReturnTo.Visit? NotInItsRoom(String Input)
        {

            var parts  = Input.Split(' ', StringSplitOptions.RemoveEmptyEntries);

            var to     = parts[0].ToLowerInvariant() switch {

                             "/msg" or "/m"
                                 => parts.Length > 1 ? JID.TryParse(parts[1]) : null,

                             // /omemo on <jid> <text>, the one of them that says something.
                             "/omemo"
                                 => parts.Length > 3 && parts[1].Equals("on", StringComparison.OrdinalIgnoreCase)
                                        ? JID.TryParse(parts[2])
                                        : null,

                             "/fix"       or "/corr"         or "/re"            or "/reply"      or
                             "/send"      or "/file"         or "/unsay"         or "/retract"    or
                             "/pm"        or "/nick"         or "/topic"         or "/subject"    or
                             "/invite"    or "/kick"         or "/ban"           or "/voice"      or
                             "/askvoice"  or "/grantvoice"   or "/denyvoice"     or "/holdnick"   or
                             "/typing"    or "/paused"       or "/roomencrypt"   or "/mark"       or
                             "/affiliations"                 or "/destroyroom"
                                 => _client?.CurrentChatPartner,

                             var other
                                 => other.StartsWith('/') ? null : _client?.CurrentChatPartner

                         };

            // Without a connection that is what there is to say.
            return to is JID somebody &&
                   _client is { IsConnected: true }
                       ? _roomsToReturnTo.OutsideOf(somebody)
                       : null;

        }

        /// <summary>
        /// The next line - or null when there will be none.
        /// </summary>
        /// <param name="Remember">Whether the arrow keys bring it back.</param>
        private static string? ReadInputLine(bool Remember = true)
        {

            if (_editor is not null)
                return _output!.ReadLine(() => Console.ReadKey(intercept: true),
                                          Remember,
                                          () => Console.KeyAvailable);

            Console.Write(BuildPrompt());

            return Console.ReadLine();

        }

        /// <summary>
        /// Asks something that has to be answered before anything happens. Only a
        /// yes is a yes; the end of the input is a no.
        /// </summary>
        private static bool Confirm(string question)
        {

            _question = question;

            try
            {
                return ReadInputLine(Remember: false)?.Trim().ToLowerInvariant() is "y" or "yes";
            }
            finally
            {
                _question = null;
            }

        }

        /// <summary>
        /// A line without a leading slash: said to whoever the conversation is
        /// with.
        /// </summary>
        private static async Task ProcessTypedLineAsync(string input)
        {

            // XEP-0045: when the current partner is a room, an ordinary
            // line belongs in it - as groupchat, which is what makes the
            // service hand it to everybody rather than to one occupant.
            //
            // The room itself and not somebody in it: asked for room/nick, the
            // client names the room as well, and what was meant for one of them
            // was said to all.
            var room = EverybodyInRoom(_client!.CurrentChatPartner) is JID everybody
                           ? _client.Room(everybody)
                           : null;

            if (room is null)
            {

                if (_client.CurrentChatPartner is JID partner)
                    await SayToOneAsync(partner, input);
                else
                    Console.WriteLine("No recipient set. Use /msg <jid> <message> or /to <jid>");

                return;

            }

            // XEP-0384 in a room: encrypted when the room can carry it, in
            // the clear when it cannot - and the line says which of the two
            // it was, exactly as a one-to-one line does. A room can carry it
            // only when it names its occupants; see /roomencrypt.
            String? messageId;
            String? inTheClear = null;

            var why = _client.OmemoEnabled
                          ? _client.CannotEncryptInRoom(room.Address)
                          : "this client has no OMEMO";

            if (why is null)
            {

                var sent = await _encryptedRoomLines.SayAsync(
                                     () => _client.SendEncryptedRoomMessageAsync(room.Address, input),
                                     line => line.MessageId,
                                     LogOnceNamed(room.Address, input));

                messageId   = sent.MessageId;
                inTheClear  = sent.Refusal;

                // A refusal between the question and the send - somebody
                // walked in whose address has not arrived. Not sent in
                // the clear behind the writer's back.
                if (sent.Refusal is not null)
                    Console.WriteLine($"  Not sent: {sent.Refusal}");

            }

            else
            {
                messageId   = await ThroughRoomAsync(room.Address, input, null,
                                                     () => _client.SendRoomMessageAsync(room.Address, input),
                                                     id => id);
                inTheClear  = why;
            }

            if (messageId is null)
                return;

            var to = _client.CurrentChatPartner!.Value;

            // Logged when the room hands it back.
            NoteOwnLine(to, messageId);

            Console.WriteLine($"  → Sent to {GetShortJid(to)}" +
                              (inTheClear is null ? "  🔒"
                             :                      $"  (in the clear: {inTheClear})"));

        }

        /// <summary>
        /// Says something to one person, or to one occupant of a room - encrypted
        /// where OMEMO is on and they have it.
        /// </summary>
        private static async Task SayToOneAsync(JID To, String Text)
        {

            var client  = _client!;
            var sent    = await ToOneAsync(To,
                                           () =>       client.SendEncryptedMessageAsync(To, Text),
                                           async () => await client.SendMessageAsync(To, Text));

            if (!WentOut(sent, To))
                return;

            NoteOwnLine(To, sent.MessageId, Encrypted: sent.Encrypted);

            Console.WriteLine($"  → Sent to {GetShortJid(To)}{HowItWent(sent)}");

            LogOwn(To, Text, ChatLogNotes.Of(sent.MessageId, null, PrivatelyTo(To), sent.Encrypted ? "encrypted" : null));

        }

        /// <summary>
        /// Sends something to one person by the rule of <see cref="LinesToOnePerson"/>
        /// - and in the clear, as ever, while OMEMO is off.
        /// </summary>
        private static async Task<LineToOnePerson> ToOneAsync(JID                    To,
                                                              Func<Task<OmemoSent>>  Encrypted,
                                                              Func<Task<String?>>    InTheClear,
                                                              Boolean                OrNotAtAll = false)

            => _client!.OmemoEnabled || OrNotAtAll
                   ? await _linesToOnePerson.SayAsync(To,
                                                      Encrypted,
                                                      InTheClear,
                                                      PrivatelyTo(To) is not null         ? OneOccupant
                                                    : _client.Room(To.Bare) is not null ? "that is a room and not a person"
                                                    :                                     null,
                                                      OrNotAtAll)
                   : new (await InTheClear(), false, null, null, []);

        private const String OneOccupant = "one occupant of a room cannot be written to encrypted";

        /// <summary>
        /// Says who cannot read it, and why nothing went when nothing did.
        /// </summary>
        /// <returns>Whether it went out.</returns>
        private static Boolean WentOut(LineToOnePerson Sent, JID To, Boolean OrNotAtAll = false)
        {

            if (Sent.NotSent is not null)
                Console.WriteLine($"[!] Not sent: {Sent.NotSent}");

            foreach (var u in Sent.Skipped)
                Console.WriteLine($"    ✗ {u.Jid}/{u.DeviceId}: {u.Reason}");

            // Not where it would not help: an answer to an encrypted line never goes
            // in the clear.
            if (Sent.NotSent is not null && !OrNotAtAll)
                Console.WriteLine($"    /omemo off {To.Bare} has lines go to them in the clear.");

            return Sent.NotSent is null;

        }

        /// <summary>
        /// Behind a line that went to one person: the lock, or why there is none.
        /// </summary>
        private static String HowItWent(LineToOnePerson Sent)
            => Sent.Encrypted              ? "  🔒"
             : Sent.InTheClear is not null ? $"  (in the clear: {Sent.InTheClear})"
             :                               "";

        private static async Task ProcessCommandAsync(string input, CancellationToken ct)
        {

            var parts   = input.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
            var command = parts[0].ToLower();
            var args    = parts.Length > 1 ? parts[1] : "";
            var client  = _client!;

            switch (command)
            {
                case "/help" or "/h" or "/?":
                    PrintHelp();
                    break;

                case "/quit" or "/q" or "/exit":
                    _running = false;
                    break;

                case "/to" or "/chat":
                    await client.SetChatPartnerAsync(string.IsNullOrEmpty(args) ? null : JID.Parse(args));
                    Console.WriteLine(client.CurrentChatPartner == null
                                          ? "Chat recipient reset"
                                          : $"Chatting with: {client.CurrentChatPartner}");
                    break;

                case "/msg" or "/m":
                    var msgParts = args.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
                    if (msgParts.Length < 2)
                    {
                        Console.WriteLine("Syntax: /msg <jid> <message>");
                    }
                    else
                    {
                        await SayToOneAsync(JID.Parse(msgParts[0]), msgParts[1]);
                    }
                    break;

                // XEP-0308: corrects the last message to the current conversation
                // partner. What stands here is the complete new text and not the
                // change to it.
                //
                // Works in a room since D135, and that is where it matters most:
                // /join makes the room the current conversation, so this needs no
                // case of its own - what it needed was for a room message to be
                // written down as correctable at all.
                case "/fix" or "/corr":
                    if (args.Length == 0)
                    {
                        Console.WriteLine("Syntax: /fix <correct text>");
                    }
                    else if (await CorrectAsync(args) is not CorrectionSent correction)
                    {
                        Console.WriteLine(client.CurrentChatPartner is null
                                              ? "No recipient set. Use /to <jid>"
                                              : EverybodyInRoom(client.CurrentChatPartner) is not null
                                                    ? "Nothing has been said in this room yet."
                                                    : "Nothing has gone out to this recipient yet.");
                    }

                    // XEP-0384: a correction goes out the way the line it corrects
                    // did, because it carries the whole new text. When that cannot
                    // be encrypted any more, nothing goes - and the line says why.
                    else if (correction.Refusal is not null)
                    {
                        Console.WriteLine($"  Not sent: {correction.Refusal}");
                    }

                    // What nobody can read does not go out, so there is nothing
                    // that was corrected.
                    else if (correction.MessageId is null)
                    {

                        Console.WriteLine($"[!] Not sent: no device of {GetShortJid(client.CurrentChatPartner!.Value)} could be given a key.");

                        foreach (var u in correction.Skipped)
                            Console.WriteLine($"    ✗ {u.Jid}/{u.DeviceId}: {u.Reason}");

                    }

                    else
                    {

                        Console.WriteLine((EverybodyInRoom(client.CurrentChatPartner) is not null
                                               ? $"  ✎ Corrected in {GetShortJid(client.CurrentChatPartner!.Value)} - everybody present sees it"
                                               : $"  ✎ Corrected to {GetShortJid(client.CurrentChatPartner!.Value)}") +
                                          (correction.Encrypted ? "  🔒" : ""));

                        foreach (var u in correction.Skipped)
                            Console.WriteLine($"    ✗ {u.Jid}/{u.DeviceId}: {u.Reason}");

                        // In a room: when the room hands it back.
                        if (EverybodyInRoom(client.CurrentChatPartner) is null)
                            LogOwn(client.CurrentChatPartner!.Value, args,
                                   ChatLogNotes.Of(correction.MessageId, null,
                                                   CorrectsWhat(client.CurrentChatPartner),
                                                   PrivatelyTo(client.CurrentChatPartner!.Value),
                                                   correction.Encrypted ? "encrypted" : null));

                    }
                    break;

                // XEP-0461: answers the last message from the current conversation
                // partner. The quoted lines travel along in the body, so that a
                // client which does not know the extension still shows what this is
                // about - encrypted, when what is answered arrived encrypted.
                case "/re" or "/reply":
                    await ProcessReplyCommandAsync(args);
                    break;

                // XEP-0045: rooms.
                case "/join" or "/j":
                    await ProcessJoinCommandAsync(args);
                    break;

                case "/part" or "/leave":
                    await ProcessPartCommandAsync(args);
                    break;

                case "/history" or "/hist":
                    await ProcessHistoryCommandAsync(args);
                    break;

                case "/send" or "/file":
                    await ProcessSendFileCommandAsync(args);
                    break;

                case "/avatar":
                    await ProcessAvatarCommandAsync(args);
                    break;

                case "/rooms":
                    ShowRooms();
                    break;

                case "/roomencrypt":
                    await ProcessRoomEncryptCommandAsync();
                    break;

                case "/destroyroom":
                    await ProcessDestroyRoomCommandAsync(args);
                    break;

                case "/affiliations":
                    await ProcessRoomAffiliationsCommandAsync(args);
                    break;

                case "/askvoice":
                    await ProcessAskVoiceCommandAsync();
                    break;

                case "/pm":
                    await ProcessRoomPrivateCommandAsync(args);
                    break;

                case "/unsay" or "/retract":
                    await ProcessRetractCommandAsync();
                    break;

                case "/grantvoice":
                    await ProcessVoiceAnswerCommandAsync(args, allow: true);
                    break;

                case "/denyvoice":
                    await ProcessVoiceAnswerCommandAsync(args, allow: false);
                    break;

                case "/holdnick":
                    await ProcessHoldNickCommandAsync(args);
                    break;

                case "/nick":
                    await ProcessNickCommandAsync(args);
                    break;

                case "/topic" or "/subject":
                    await ProcessTopicCommandAsync(args);
                    break;

                case "/invite":
                    await ProcessInviteCommandAsync(args);
                    break;

                case "/decline":
                    await ProcessDeclineCommandAsync(args);
                    break;

                case "/kick":
                    await ProcessKickCommandAsync(args);
                    break;

                case "/ban":
                    await ProcessBanCommandAsync(args);
                    break;

                case "/voice":
                    await ProcessVoiceCommandAsync(args);
                    break;

                case "/status" or "/s":
                    await ProcessStatusCommandAsync(args);
                    break;

                // === ROSTER COMMANDS ===

                case "/roster" or "/list" or "/contacts":
                    PrintRoster(args);
                    break;

                case "/online":
                    PrintOnlineContacts();
                    break;

                case "/add":
                    await AddContactAsync(args);
                    break;

                case "/remove" or "/del":
                    if (string.IsNullOrEmpty(args))
                    {
                        Console.WriteLine("Syntax: /remove <jid>");
                    }
                    else
                    {
                        await client.RemoveContactAsync(JID.Parse(args));
                        Console.WriteLine($"Contact removed: {args.Trim()}");
                    }
                    break;

                case "/accept":
                    var accepted = await client.AcceptSubscriptionAsync(OptionalJID(args));
                    Console.WriteLine(accepted == null
                                          ? "No pending contact requests."
                                          : $"Contact request accepted: {accepted}");
                    break;

                case "/deny":
                    var denied = await client.DenySubscriptionAsync(OptionalJID(args));
                    Console.WriteLine(denied == null
                                          ? "No pending contact requests."
                                          : $"Contact request denied: {denied}");
                    break;

                case "/info":
                    ShowContactInfo(args);
                    break;

                case "/groups":
                    PrintGroups();
                    break;

                case "/pending":
                    PrintPendingSubscriptions();
                    break;

                // === XEP-0085: CHAT STATE ===

                case "/typing":
                    if (!await client.SendChatStateAsync(ChatState.Composing))
                        Console.WriteLine("No recipient set. Use /to <jid>");
                    else
                        Console.WriteLine($"⌨️ Typing indicator sent to {GetShortJid(client.CurrentChatPartner!.Value)}");
                    break;

                case "/paused":
                    if (!await client.SendChatStateAsync(ChatState.Paused))
                        Console.WriteLine("No recipient set. Use /to <jid>");
                    break;

                case "/gone":
                    var left = await client.LeaveChatAsync();
                    Console.WriteLine(left == null ? "No chat active." : "Chat ended");
                    break;

                // === XEP-0060: PUBSUB ===

                case "/pubsub":
                    await ProcessPubSubCommandAsync(args);
                    break;

                // === OTHERS ===

                case "/carbons":
                    Console.WriteLine(client.CarbonsEnabled
                                          ? "✓ Message Carbons are ENABLED"
                                          : "✗ Message Carbons are NOT enabled");
                    break;

                case "/raw":
                    _showRawXml = !_showRawXml;
                    Console.WriteLine($"Raw XML display: {(_showRawXml ? "ON" : "OFF")}");
                    break;

                case "/who":
                    PrintOwnStatus();
                    break;

                case "/ping":
                    await ProcessPingCommandAsync(args, ct);
                    break;

                case "/disco":
                    await ProcessDiscoCommandAsync(args, ct);
                    break;

                case "/features":
                    Console.WriteLine("Server features:");
                    foreach (var feature in client.ServerFeatures)
                        Console.WriteLine($"  {feature}");

                    Console.WriteLine("\nLocally supported features:");
                    foreach (var feature in client.LocalFeatures)
                        Console.WriteLine($"  {feature}");
                    break;

                case "/mark":
                    await ProcessMarkCommandAsync(args);
                    break;

                case "/sm":
                    await ProcessStreamManagementCommandAsync(args);
                    break;

                case "/csi":
                    await ProcessClientStateCommandAsync(args);
                    break;

                case "/omemo":
                    await ProcessOmemoCommandAsync(args);
                    break;

                case "/keepalive":
                    ProcessKeepaliveCommand(args);
                    break;

                case "/reconnect":
                    if (client.IsConnected)
                    {
                        Console.WriteLine("[*] Already connected. Disconnect first with /disconnect");
                    }
                    else
                    {
                        Console.WriteLine("[*] Manual reconnect...");
                        await client.ConnectAsync(ct);
                    }
                    break;

                case "/disconnect":
                    Console.WriteLine("[*] Disconnecting...");
                    await client.DisconnectAsync();
                    LogConnection(_connectionNotes?.CalledOff());
                    Console.WriteLine("[+] Disconnected");
                    break;

                default:
                    Console.WriteLine($"Unknown command: {command}. Type /help for help.");
                    break;
            }

        }

        /// <summary>
        /// The address that was typed, or null when none was - for commands that
        /// know what is meant without one.
        /// </summary>
        private static JID? OptionalJID(String args)
            => args.Trim().Length == 0
                   ? null
                   : JID.Parse(args.Trim());

        /// <summary>
        /// XEP-0461: answers the last message that came from the current
        /// conversation partner.
        /// </summary>
        /// <remarks>
        /// <b>The last one that can be answered</b>, which is not always the last
        /// one: a message out of a room without a name assigned by the room has no
        /// reference everybody present would read the same way, and is therefore
        /// never remembered here. That is a limit of the protocol and not of this
        /// console, and saying so is more use than an answer that points somewhere
        /// different for every reader.
        ///
        /// <b>Encrypted as the conversation is.</b> The reference and the marking
        /// of the quotation go inside the envelope then, where only the reader sees
        /// who answered whom. A line that arrived encrypted is never answered in
        /// the clear, because the answer would quote it.
        /// </remarks>
        private static async Task ProcessReplyCommandAsync(String args)
        {

            var client = _client;

            if (client is null)
                return;

            if (args.Length == 0)
            {
                Console.WriteLine("Syntax: /re <answer>");
                return;
            }

            if (client.CurrentChatPartner is null)
            {
                Console.WriteLine("No recipient set. Use /to <jid>");
                return;
            }

            XMPPMessage? answered;

            lock (_lastFrom)
                _lastFrom.TryGetValue(client.CurrentChatPartner.Value.Bare.ToString(), out answered);

            if (answered is null)
            {
                Console.WriteLine("Nothing has arrived from this contact in this session.");
                return;
            }

            if (answered.ReplyableId is not String replyToId)
            {
                Console.WriteLine("That message carries no name that could be answered.");
                return;
            }

            // XEP-0384 with XEP-0461: an answer carries the answered line along as
            // its quotation, so a line that arrived encrypted is answered encrypted
            // or not at all. Since Ratatoskr 4b926ff there is an encrypted answer
            // to send - and a decrypted line in a room now comes with the name the
            // room gave it, so it can be answered at all. Before, it could not;
            // afterwards, on the plain path, its text would have gone back into
            // the room in the clear.
            var encrypted   = _arrivedEncrypted.TryGetValue(answered, out _);
            var sealedUp    = false;
            var inTheClear  = (String?) null;
            var sentAs      = (String?) null;
            var answers     = $"answers {ChatLogNotes.Quoted(replyToId)}";

            // In a room by the rule an ordinary line follows there: encrypted when
            // the room can carry it, in the clear when it cannot - and then only
            // if what is quoted was in the clear already.
            if (answered.Type == MessageType.GroupChat)
            {

                var room = answered.From.Bare;
                var why  = client.OmemoEnabled
                               ? client.CannotEncryptInRoom(room)
                               : "this client has no OMEMO";

                if (why is null)
                {

                    var sent = await _encryptedRoomLines.SayAsync(
                                         () => client.SendEncryptedRoomReplyAsync(room,
                                                                                  args,
                                                                                  replyToId,
                                                                                  replyToAuthor:  answered.From,
                                                                                  quotedText:     answered.Text,
                                                                                  quotedAuthor:   answered.From.Resourcepart),
                                         line => line.MessageId,
                                         LogOnceNamed(room, args, answers));

                    if (sent.Refusal is not null)
                    {
                        Console.WriteLine($"  Not sent: {sent.Refusal}");
                        return;
                    }

                    sealedUp  = true;
                    sentAs    = sent.MessageId;

                }

                else if (encrypted)
                {
                    Console.WriteLine($"  Not sent: that line arrived encrypted and the answer quotes it - " +
                                      $"here it would go out in the clear ({why}).");
                    return;
                }

                else
                {
                    sentAs      = await ThroughRoomAsync(room, args, answers,
                                                         () => client.ReplyToAsync(answered, args),
                                                         id => id);
                    inTheClear  = why;
                }

            }

            // One to one by the rule a line there follows - and what arrived
            // encrypted is answered encrypted or not at all.
            else
            {

                var sent = await ToOneAsync(answered.From,
                                            () =>       client.SendEncryptedReplyAsync(answered.From,
                                                                                       args,
                                                                                       replyToId,
                                                                                       replyToAuthor:  answered.From,
                                                                                       quotedText:     answered.Text),
                                            async () => await client.ReplyToAsync(answered, args),
                                            OrNotAtAll: encrypted);

                // An answer nobody can open is not to be passed off as an answer. It
                // did not go out either, so nothing below is true of it - not the
                // lock, and not the line it would be shown as answering.
                if (!WentOut(sent, answered.From, OrNotAtAll: encrypted))
                    return;

                sealedUp    = sent.Encrypted;
                inTheClear  = sent.InTheClear;
                sentAs      = sent.MessageId;

            }

            NoteOwnLine(answered.Type == MessageType.GroupChat ? answered.From.Bare : answered.From,
                        sentAs,
                        Encrypted: sealedUp);

            Console.ForegroundColor = ConsoleColor.DarkGray;
            Console.WriteLine($"  ↩ {Shorten(answered.Text)}");
            Console.ResetColor();

            // To everybody in a room: when the room hands it back.
            if (answered.Type != MessageType.GroupChat)
                LogOwn(answered.From, args,
                       ChatLogNotes.Of(sentAs, null,
                                       answers,
                                       PrivatelyTo(answered.From),
                                       sealedUp ? "encrypted" : null));

            Console.WriteLine($"  Answered to {GetShortJid(client.CurrentChatPartner.Value)}" +
                              (sealedUp               ? "  🔒"
                             : inTheClear is not null ? $"  (in the clear: {inTheClear})"
                             :                          ""));

        }

        /// <summary>
        /// A line of somebody else's text, short enough to stand as a reminder of
        /// which message is being answered.
        /// </summary>
        private static String Shorten(String text)
        {

            var line = DisplayText.Line(text.Trim());

            return line.Length <= 60
                       ? line
                       : line[..57] + "...";

        }

        #region XEP-0363 and XEP-0454: sending a file

        /// <summary>
        /// Sends a file to whoever the conversation is with.
        /// </summary>
        /// <remarks>
        /// <b>The only way to send something that is not text</b>, and the reason
        /// it took until now is that it needs two protocols: the slot over the
        /// stream, the bytes over HTTPS.
        ///
        /// <c>-e</c> encrypts it first (XEP-0454), and then the storage host holds
        /// bytes it cannot read. What that buys is written out in the answer rather
        /// than assumed, because <c>aesgcm://</c> looks like more than it is: the
        /// key travels in the URL to whoever gets the message, so whoever can read
        /// the message can read the file.
        ///
        /// <b>So with OMEMO on, that message goes encrypted as well, or not at
        /// all</b> - it used to go in the clear, in an encrypted room too, and the
        /// server carrying it could read the file. Only where nothing can be
        /// encrypted does it still go in the clear, and then the answer says so:
        /// without OMEMO, in a room that does not name everybody, and to one
        /// occupant alone.
        /// </remarks>
        private static async Task ProcessSendFileCommandAsync(String args)
        {

            var client = _client;

            if (client?.CurrentChatPartner is not JID partner)
            {
                Console.WriteLine("No conversation open. Use /to <jid> or /join <room>");
                return;
            }

            var encrypted = false;
            var path      = args.Trim();

            if (path.StartsWith("-e ", StringComparison.Ordinal))
            {
                encrypted = true;
                path      = path[3..].Trim();
            }

            if (path.Length == 0)
            {
                Console.WriteLine("Usage: /send [-e] <path>      (-e encrypts it, XEP-0454)");
                return;
            }

            path = path.Trim('"');

            var file = new FileInfo(path);

            if (!file.Exists)
            {
                Console.WriteLine($"There is no file at {path}");
                return;
            }

            // Asked before the file is read from disk, because a service that
            // announces a limit says so here and nowhere else - and finding out
            // after reading a hundred megabytes is a worse way to learn it.
            var service = await client.DiscoverUploadServiceAsync();

            if (service is null)
            {
                Console.WriteLine("This server has no upload service, so a file cannot be sent from here.");
                return;
            }

            if (service.IsTooLarge(file.Length))
            {
                Console.WriteLine($"{file.Name} is {file.Length} bytes and the service takes " +
                                  $"{service.MaxFileSize} at most.");
                return;
            }

            Console.WriteLine($"Sending {file.Name} ({file.Length} bytes){(encrypted ? ", encrypted" : "")}…");

            await using var content = file.OpenRead();

            // The name and not the address: that one carries the key when the file
            // went encrypted.
            var what = $"sent: {file.Name}  ({file.Length} bytes{(encrypted ? ", encrypted" : "")})";
            var room = EverybodyInRoom(partner);
            var type = room is null ? MessageType.Chat : MessageType.GroupChat;

            // Why the key of an encrypted file has to go in the clear, or null
            // when it does not.
            var inTheClear = !encrypted                         ? null
                           : !client.OmemoEnabled               ? "this client has no OMEMO"
                           : room is JID everybody              ? client.CannotEncryptInRoom(everybody)
                           : PrivatelyTo(partner) is not null   ? OneOccupant
                           :                                      null;

            var sealedUp   = encrypted && inTheClear is null;
            var notSent    = (String?) null;

            FileSent sent;

            if (sealedUp && room is JID sealedRoom)
            {

                var when    = DateTime.Now;
                var inRoom  = await _encryptedRoomLines.SayAsync(
                                        () => client.SendOmemoRoomFileAsync(sealedRoom, content, file.Name),
                                        outcome => outcome.MessageId,
                                        (sentAs, named) => _chatLog?.Media(sealedRoom.Bare.ToString(), when, what,
                                                                           ChatLogNotes.Of(named, sentAs, null, "encrypted")));

                sent     = new FileSent(inRoom.Upload, inRoom.MessageId);
                notSent  = inRoom.Message?.Refusal is String refusal ? $"Not sent: {refusal}" : null;

            }

            else if (sealedUp)
            {

                var toOne   = await client.SendOmemoFileAsync(partner, content, file.Name);

                sent     = new FileSent(toOne.Upload, toOne.MessageId);
                notSent  = toOne.Message is { Readable: false } nobody ? NotSentEncrypted(nobody, partner.Bare.ToString()) : null;

                foreach (var u in toOne.Message?.Skipped ?? [])
                    Console.WriteLine($"    ✗ {u.Jid}/{u.DeviceId}: {u.Reason}");

            }

            // In the clear a room hands it back readable, whether the file is
            // encrypted or not.
            else
                sent = await ThroughRoomAsync(
                                 room,
                                 what,
                                 null,
                                 () => encrypted
                                           ? client.SendEncryptedFileAsync(partner, content, file.Name,
                                                                           type)
                                           : client.SendFileAsync(partner, content, file.Length, file.Name,
                                                                  HttpFileUpload.GuessContentType(file.Name),
                                                                  type),
                                 outcome => outcome.MessageId,
                                 IsFile: true
                             );

            // The message could not be encrypted. Not the same one in the clear:
            // it is the message that carries the key.
            if (notSent is not null)
            {

                Console.WriteLine(notSent);

                if (sent.Upload.Uploaded)
                    Console.WriteLine("The file is up, encrypted, and nobody was told where.");

                return;

            }

            if (!sent.Sent)
            {

                // Told apart, because they are fixed in different places: a refusal
                // came from the service over XMPP, a status came from the HTTP end
                // of it, and neither means the other.
                //
                // An address and still nothing sent: a file that was encrypted and
                // would be fetched over http. The key travels on the address, so
                // none was made for it.
                Console.WriteLine(sent.Upload.Url        is not null ? "Not sent: this server hands files out over http, and an address in the clear " +
                                                                       "would give the key away. The file is up, encrypted, and nobody was told where."
                                : sent.Upload.Refusal    is not null ? $"Refused: {sent.Upload.Refusal}"
                                : sent.Upload.HttpStatus is not null ? $"The upload was refused with HTTP {(Int32) sent.Upload.HttpStatus}"
                                : "Nothing was sent, and the service said nothing either.");

                if (sent.Upload.MaxFileSize is Int64 limit)
                    Console.WriteLine($"It would take {limit} bytes.");

                return;

            }

            NoteOwnLine(partner, sent.MessageId, Encrypted: sealedUp);

            // In a room: when the room hands it back.
            if (room is null)
                _chatLog?.Media(partner.Bare.ToString(), DateTime.Now, what,
                                ChatLogNotes.Of(sent.MessageId, null, PrivatelyTo(partner), sealedUp ? "encrypted" : null));

            Console.WriteLine(sealedUp   ? "Sent.  🔒  Neither the storage nor a server on the way can read the file."
                            : encrypted  ? $"Sent.  (its key in the clear: {inTheClear})  The storage is holding bytes it cannot " +
                                            "read; a server that carries the message can read the file."
                            :              "Sent.");

        }

        /// <summary>
        /// XEP-0308: corrects the last line said to whoever the conversation is
        /// with - and leaves it to a room to have that logged.
        /// </summary>
        /// <remarks>
        /// Whether it goes encrypted is decided by the line it corrects, and that is
        /// known only afterwards. In a room it is therefore expected back on both
        /// ways, and goes on one.
        /// </remarks>
        private static Task<CorrectionSent?> CorrectAsync(String Text)
        {

            var client  = _client!;
            var what    = CorrectsWhat(client.CurrentChatPartner);

            if (EverybodyInRoom(client.CurrentChatPartner) is not JID room)
                return client.CorrectLastAsync(Text);

            return _encryptedRoomLines.SayAsync(
                       () => ThroughRoomAsync(room, Text, what,
                                              () => client.CorrectLastAsync(Text),
                                              sent => sent is { Encrypted: false } ? sent.MessageId : null),
                       sent => sent is { Encrypted: true } ? sent.MessageId : null,
                       LogOnceNamed(room, Text, what)
                   );

        }

        /// <summary>
        /// The room, when this address stands for everybody in it - and null for a
        /// person and for one occupant alone.
        /// </summary>
        private static JID? EverybodyInRoom(JID? Partner)
            => Partner is JID partner && partner.Resourcepart is null
                   ? _client?.Room(partner)?.Address
                   : null;

        #endregion

        #region XEP-0084: avatars

        /// <summary>
        /// One's own picture, or somebody else's.
        /// </summary>
        /// <remarks>
        /// <b>A terminal cannot show a face</b>, so what this does instead is say
        /// what there is and put it where something else can open it. That is not a
        /// consolation prize: the useful half of an avatar for a console is knowing
        /// that a contact has one and being able to get at it.
        /// </remarks>
        private static async Task ProcessAvatarCommandAsync(String args)
        {

            var client = _client;

            if (client is null)
            {
                Console.WriteLine("Not connected.");
                return;
            }

            var argument = args.Trim().Trim('"');

            if (argument.Length == 0)
            {
                Console.WriteLine("Usage: /avatar <path>         publish this picture");
                Console.WriteLine("       /avatar off            take it down");
                Console.WriteLine("       /avatar <jid>          fetch somebody's and say where it went");
                return;
            }

            // Taking it down. An empty <metadata/> and not silence: a node left
            // alone goes on announcing the old picture to everybody who subscribes
            // later.
            if (argument.Equals("off", StringComparison.OrdinalIgnoreCase))
            {

                Console.WriteLine(await client.RemoveAvatarAsync()
                                      ? "Your picture is down."
                                      : "The server would not take the removal.");

                return;

            }

            // Somebody else's.
            if (JID.TryParse(argument, out var who) && argument.Contains('@'))
            {
                await ShowAvatarOfAsync(client, who);
                return;
            }

            // One's own.
            var file = new FileInfo(argument);

            if (!file.Exists)
            {
                Console.WriteLine($"There is no file at {argument} - and it is not a JID either.");
                return;
            }

            var image = await File.ReadAllBytesAsync(file.FullName);

            if (image.Length > UserAvatar.MaxImageBytes)
            {
                Console.WriteLine($"{file.Name} is {image.Length} bytes; an avatar travels in a stanza " +
                                  $"and this client reads at most {UserAvatar.MaxImageBytes}.");
                return;
            }

            var info = await client.PublishAvatarAsync(image, HttpFileUpload.GuessContentType(file.Name));

            Console.WriteLine(info is not null
                                  ? $"Published: {info}"
                                  : "The server would not take it. Does it do personal eventing (XEP-0163)?");

        }

        /// <summary>
        /// Fetches a contact's picture and writes it down.
        /// </summary>
        private static async Task ShowAvatarOfAsync(XMPPClient client, JID who)
        {

            var infos = await client.FetchAvatarInfoAsync(who.Bare);

            // Three answers and not two. Null is "could not ask"; empty is "that
            // person has no picture", which is an answer; anything else is one.
            if (infos is null)
            {
                Console.WriteLine($"{GetShortJid(who.Bare)} could not be asked - no such account, or the " +
                                   "server keeps no such node.");
                return;
            }

            if (infos.Count == 0)
            {
                Console.WriteLine($"{GetShortJid(who.Bare)} has no picture.");
                return;
            }

            foreach (var info in infos)
                Console.WriteLine($"  {info}");

            var usable = infos.FirstOrDefault(i => i.Url is null);

            if (usable is null)
            {
                Console.WriteLine("  Only offered over HTTP, which this client does not follow: an address " +
                                  "a contact put in a stanza is not one to fetch unasked.");
                return;
            }

            var avatar = await client.FetchAvatarAsync(who.Bare, usable);

            if (avatar is null)
            {
                Console.WriteLine("  The picture could not be fetched - or the bytes were not the ones " +
                                  "announced, which is the same to whoever wanted to look at it.");
                return;
            }

            var into = Path.Combine(Path.GetTempPath(),
                                    $"avatar-{who.Bare.ToString().Replace('@', '-')}-{usable.Id[..8]}.bin");

            await File.WriteAllBytesAsync(into, avatar.Data);

            Console.WriteLine($"  Written to {into}");

        }

        #endregion

        #region XEP-0313: the archive

        /// <summary>
        /// XEP-0313: what was said before, out of the archive the server kept.
        /// </summary>
        /// <remarks>
        /// <b>The room's archive for a room and one's own for a person</b>, which
        /// are two different archives asked at two different addresses. For a room
        /// that distinction is the whole point: our own server never saw a word of
        /// what was said in there before we walked in.
        /// </remarks>
        private static async Task ProcessHistoryCommandAsync(String args)
        {

            var client = _client;

            if (client?.CurrentChatPartner is not JID partner)
            {
                Console.WriteLine("No conversation open. Use /to <jid> or /join <room>");
                return;
            }

            if (!Int32.TryParse(args.Trim(), out var howMany) || howMany <= 0)
                howMany = 20;

            var room = client.Room(partner);

            var page = room is not null
                           ? await client.RoomHistoryAsync(room.Address, howMany)
                           : await client.LastFromArchiveAsync(partner, howMany);

            if (page is null)
            {

                // Not the same as an empty archive, and worth telling apart: this
                // one did not answer. For a room it also explains something else -
                // a room that keeps nothing assigns no name to a message, so
                // nothing said in it can be answered with /re either (XEP-0461,
                // section 4).
                Console.WriteLine(room is not null
                                      ? $"{GetShortJid(partner)} keeps no archive, so nothing said there " +
                                        "can be looked up - or answered."
                                      : "This server kept no archive of that conversation, or refused to say.");

                return;

            }

            if (page.Empty)
            {
                Console.WriteLine("The archive has nothing for this conversation.");
                return;
            }

            ShowArchive(page, partner);

        }

        /// <summary>
        /// A page out of an archive, oldest first.
        /// </summary>
        /// <remarks>
        /// <b>Dimmed, and with the date.</b> None of it is happening now, and a
        /// time of day alone would say it is: the whole difficulty of an archive on
        /// a screen is that it looks exactly like a conversation.
        /// </remarks>
        private static void ShowArchive(ArchivePage Page, JID Partner)
        {

            using var scope = Output();

            Console.ForegroundColor = ConsoleColor.DarkGray;
            Console.WriteLine($"--- {Page.Messages.Count} from the archive of {GetShortJid(Partner)}" +
                              (Page.Complete ? "" : ", and there is more before them") + " ---");

            foreach (var entry in Page.Messages)
            {

                var who = entry.Message.From.Resourcepart is String nick &&
                          entry.Message.Type == MessageType.GroupChat
                              ? nick
                              : GetShortJid(entry.Message.From.Bare);

                Console.WriteLine($"[{entry.Timestamp.ToLocalTime():dd.MM. HH:mm}] {DisplayText.Line(who)}: {DisplayText.Message(entry.Message.Text)}");

            }

            Console.WriteLine(Page.Complete
                                  ? "--- that is all of it ---"
                                  : $"--- /history {Page.Messages.Count * 2} for more ---");

            Console.ResetColor();

        }

        #endregion

        #region XEP-0045: rooms

        /// <summary>
        /// The room the typed line would go to, or null.
        /// </summary>
        private static MucRoom? CurrentRoom
            => _client?.CurrentChatPartner is JID partner
                   ? _client.Room(partner)
                   : null;

        /// <summary>
        /// XEP-0045: enters a room and makes it the current conversation.
        /// </summary>
        /// <remarks>
        /// <b>The room is unlocked when it turns out to be new.</b> A room that a
        /// join brought into being is locked until its owner configures it, and
        /// nobody else can enter in the meantime - so leaving that step out gives
        /// somebody a room only they can see, with nothing anywhere saying so.
        /// </remarks>
        private static async Task ProcessJoinCommandAsync(String args)
        {

            var client = _client;

            if (client is null)
                return;

            var parts = args.Split(' ', StringSplitOptions.RemoveEmptyEntries);

            if (parts.Length == 0)
            {
                Console.WriteLine("Syntax: /join <room@service> [nick]");
                return;
            }

            if (!JID.TryParse(parts[0], out var room))
            {
                Console.WriteLine($"'{parts[0]}' is not an address.");
                return;
            }

            // One at a time - see RoomsToReturnTo.
            await _roomsToReturnTo.StopAsync(room);

            var nick     = parts.Length > 1 ? parts[1] : client.BareJid.Localpart ?? "guest";
            var outcome  = await client.JoinRoomAsync(room, nick);

            if (outcome.TimedOut)
            {
                _roomsToReturnTo.GiveUp(room, "it does not answer");
                Console.WriteLine($"{GetShortJid(room)} did not answer.");
                return;
            }

            if (!outcome.Joined)
            {

                // Whatever was still trying to get in there ended above.
                _roomsToReturnTo.GiveUp(room, WhyNot(outcome.Refusal!, nick).Refusal!);

                // The condition is the whole of what a person can act on: a taken
                // nickname is worth trying again with another, a ban is not.
                Console.WriteLine(outcome.Refusal!.Condition switch {
                    "conflict"               => $"The name '{nick}' is taken in there. Try /join {parts[0]} <other>",
                    "not-authorized"         => "That room wants a password, and this console cannot send one yet.",
                    "registration-required"  => "That room is members-only.",
                    "forbidden"              => "You are banned from that room.",
                    _                        => $"The room refused: {outcome.Refusal}"
                });

                return;

            }

            var joined = outcome.Room!;

            if (joined.WasCreated && !await client.CreateInstantRoomAsync(joined.Address))
                Console.WriteLine("  The room is new and stayed locked - nobody else can enter it.");

            await client.SetChatPartnerAsync(joined.Address);

            Console.ForegroundColor = ConsoleColor.Cyan;
            Console.WriteLine($"  → In {GetShortJid(joined.Address)} as '{joined.Nick}'" +
                              (joined.WasCreated ? " (new room)" : "") +
                              $", {joined.Occupants.Count} present" +
                              (joined.IsNonAnonymous ? " - this room shows everybody's real address" : ""));
            Console.ResetColor();

            // XEP-0313: walking into a room and seeing nothing is walking in blind.
            // A newly created one has nothing to show, and asking would only produce
            // a line saying so.
            if (!joined.WasCreated)
            {

                var before = await client.RoomHistoryAsync(joined.Address, 10);

                if (before is null)
                {
                    Console.ForegroundColor = ConsoleColor.DarkGray;
                    Console.WriteLine("           This room keeps no archive - nothing said here can be " +
                                      "looked up, or answered.");
                    Console.ResetColor();
                }

                else if (!before.Empty)
                    ShowArchive(before, joined.Address);

            }

        }

        /// <summary>
        /// Notes that we are in this room, and how what is said there goes out.
        /// </summary>
        private static void NoteRoom(MucRoom Room)
            => _roomsToReturnTo.Entered(Room.Address,
                                        Room.Nick,
                                        _client!.OmemoEnabled &&
                                        _client .CannotEncryptInRoom(Room.Address) is null);

        /// <summary>
        /// XEP-0045: enters a room once more, after an outage.
        /// </summary>
        /// <remarks>
        /// As <c>/join</c> does, but nobody asked for it just now: the conversation
        /// stays the one it is, and of what was said before only the part is shown
        /// that was missed - see <see cref="RoomLinesSeen"/>.
        /// </remarks>
        private static async Task<RoomsToReturnTo.Answer> EnterAgainAsync(RoomsToReturnTo.Visit Visit, CancellationToken CancellationToken)
        {

            var client   = _client!;

            // More than the usual twenty, where a room gives more to whoever asks.
            var outcome  = await client.JoinRoomAsync(Visit.Room,
                                                      Visit.Nick,
                                                      historyMaxStanzas:  200,
                                                      cancellationToken:  CancellationToken);

            if (outcome.TimedOut)
                return new ("it does not answer");

            if (outcome.Refusal is StanzaError refusal)
                return WhyNot(refusal, Visit.Nick);

            var room  = outcome.Room!;
            var more  = "";

            // Not kept by its service, which was started anew: what it was set to
            // is gone with it.
            if (room.WasCreated)
                more = await client.CreateInstantRoomAsync(room.Address, CancellationToken)
                           ? " - as a new room, the old one was gone"
                           : " - as a new room which stayed locked, so nobody else can enter it";

            WriteSystemMessage($"Back in {room.Address} as '{room.Nick}', {room.Occupants.Count} present{more}");

            _chatLog?.System(DateTime.Now,
                             $"back in the room as '{room.Nick}'" +
                             (Visit.Since is DateTime since ? $", away since {since:yyyy-MM-dd HH:mm:ss}" : "") +
                             more,
                             room.Address.ToString());

            // Said before the first line and not after it.
            if (Visit.Encrypted && client.CannotEncryptInRoom(room.Address) is String why)
                WriteWarning($"What is said in {room.Address} went out encrypted before, and goes out in the clear now: {why}");

            return new (null);

        }

        /// <summary>
        /// Why a room does not let us in, and whether asking again would be of use.
        /// </summary>
        private static RoomsToReturnTo.Answer WhyNot(StanzaError Refusal, String Nick)

            => Refusal.Condition switch {
                   "conflict"               => new ($"the name '{Nick}' is taken in there"),
                   "not-authorized"         => new ("it wants a password",  IsFinal: true),
                   "registration-required"  => new ("it is members-only",   IsFinal: true),
                   "forbidden"              => new ("we are banned from it", IsFinal: true),
                   "not-allowed"            => new ("it is gone, and may not be created again", IsFinal: true),
                   _                        => new (DisplayText.Line(Refusal.ToString()))
               };

        /// <summary>
        /// XEP-0045: leaves the current room.
        /// </summary>
        private static async Task ProcessPartCommandAsync(String args)
        {

            // One we have not got back into yet, or were thrown out of.
            if (_client?.CurrentChatPartner is JID partner && _roomsToReturnTo.IsOutside(partner))
            {

                _roomsToReturnTo.Forget(partner);

                await _roomsToReturnTo.StopAsync(partner);
                await _client.SetChatPartnerAsync(null);

                Console.WriteLine($"  Not going back into {partner.Bare}");
                return;

            }

            var room = CurrentRoom;

            if (room is null)
            {
                Console.WriteLine("This conversation is not a room. /rooms shows which are.");
                return;
            }

            // Before it is asked for and not after: the answer may be quicker, and
            // whoever is still noted then was thrown out.
            _roomsToReturnTo.Forget(room.Address);

            try
            {
                await _client!.LeaveRoomAsync(room.Address, args.Length > 0 ? args : null);
            }
            catch
            {
                NoteRoom(room);
                throw;
            }

            await _client.SetChatPartnerAsync(null);

            Console.WriteLine($"  Left {GetShortJid(room.Address)}");

        }

        /// <summary>
        /// XEP-0045, section 10.2.1 and XEP-0384: makes the current room one that
        /// can be written in encrypted.
        /// </summary>
        /// <remarks>
        /// <b>It changes the room for everybody in it</b>, so it is asked for and
        /// not done quietly as a side effect of somebody wanting a lock: from then
        /// on every occupant can see who every other occupant really is. That is the
        /// price of encrypting to them - one encrypts to the devices of an address,
        /// and a semi-anonymous room hands out nicknames.
        ///
        /// And it helps only the people who come in afterwards. A service is not
        /// obliged to send the occupants again, and Prosody does not: whoever is
        /// already standing in the room stays nameless until they send a presence of
        /// their own. Said here rather than discovered, because the room will
        /// otherwise look configured and still refuse.
        /// </remarks>

        /// <summary>
        /// XEP-0045, section 10.9: takes this room down for everybody.
        /// </summary>
        /// <remarks>
        /// Asked before it is done, like <c>/roomencrypt</c> and for a stronger
        /// reason: this one cannot be undone by anybody, and it happens to
        /// everybody who is standing in the room.
        ///
        /// The argument is an <b>alternative</b>, not a reason, and that ordering is
        /// deliberate. The service hands the alternative to every occupant, and it
        /// is the only part of a destruction that is of use to them - so it is the
        /// easy thing to type, and the reason comes after it.
        /// </remarks>

        /// <summary>
        /// XEP-0045, section 8.6: asks a moderated room to be allowed to speak.
        /// </summary>
        /// <remarks>
        /// Says what it does and does not promise: nobody answers a voice request,
        /// so the only thing that will ever come back is a line saying the role
        /// changed, whenever a moderator gets round to it.
        /// </remarks>
        /// <summary>
        /// XEP-0045, section 7.5: says something to one occupant and to nobody
        /// else in the room.
        /// </summary>
        /// <remarks>
        /// By nickname, because that is what one has: a semi-anonymous room gives
        /// out no real addresses, and the room is what routes this.
        /// </remarks>
        /// <summary>
        /// XEP-0424: takes back the last thing this console said here.
        /// </summary>
        /// <remarks>
        /// <b>It is a request and never a deletion</b>, and the line says so.
        /// What the far side does with it is theirs to decide: a client may hide
        /// the line, mark it, or ignore the extension entirely and show the
        /// fallback sentence. Whoever needs something unsaid needs not to have
        /// said it.
        /// </remarks>
        private static async Task ProcessRetractCommandAsync()
        {

            if (_client?.CurrentChatPartner is not JID where)
            {
                Console.WriteLine("No conversation. Use /to <jid> or /join <room>.");
                return;
            }

            // The room, or the one occupant the conversation is with - and what was
            // said to the one is taken back there and nowhere else.
            var to = RecipientOf(where);

            if (!_lastOwn.TryGetValue(to.ToString(), out var last))
            {
                Console.WriteLine("  Nothing has gone out here in this session.");
                return;
            }

            // XEP-0384: taken back the way it was said. In the clear, a
            // retraction of an encrypted line names it beside the encryption, and
            // tells everybody watching that its author wanted it gone.
            if (!last.Encrypted)
                await ThroughRoomAsync(last.Type == MessageType.GroupChat ? to : null,
                                       TookBack(last.Id),
                                       Retraction,
                                       () => _client.RetractMessageAsync(to, last.Id, last.Type),
                                       id => id);

            else if (last.Type == MessageType.GroupChat)
            {

                var sent = await _encryptedRoomLines.RetractAsync(
                                     () => _client.SendEncryptedRoomRetractionAsync(to, last.Id),
                                     retraction => retraction.MessageId);

                // Somebody joined whom the room does not name, or the room stopped
                // naming everybody. Nothing goes - not the same request in the clear.
                if (sent.Refusal is not null)
                {
                    Console.WriteLine($"  Not sent: {sent.Refusal}");
                    return;
                }

            }

            else
            {

                var sent = await _client.SendEncryptedRetractionAsync(to, last.Id);

                // The request did not go, so the line is not taken back and stays
                // the one that can be asked about again.
                if (!sent.Readable)
                {

                    Console.WriteLine(NotSentEncrypted(sent, to.ToString()));

                    foreach (var u in sent.Skipped)
                        Console.WriteLine($"    ✗ {u.Jid}/{u.DeviceId}: {u.Reason}");

                    return;

                }

            }

            // This entry and no other: a line said while the request was under way
            // has taken its place already, and that one was not taken back.
            _lastOwn.TryRemove(new (to.ToString(), last));

            if (last.Encrypted || last.Type != MessageType.GroupChat)
                LogOwn(to, TookBack(last.Id),
                       ChatLogNotes.Join(Retraction, PrivatelyTo(to), last.Encrypted ? "encrypted" : null));

            Console.ForegroundColor = ConsoleColor.DarkYellow;
            Console.WriteLine($"  \u21B6 Taken back ({last.Id})" + (last.Encrypted ? "  \uD83D\uDD12" : ""));
            Console.ResetColor();

            Console.ForegroundColor = ConsoleColor.DarkGray;
            Console.WriteLine("  A request and not a deletion: what the other side does with it " +
                              "is theirs to decide, and the archive keeps its own copy.");
            Console.ResetColor();

        }

        private static async Task ProcessRoomPrivateCommandAsync(String args)
        {

            var room = CurrentRoom;

            if (room is null)
            {
                Console.WriteLine("This conversation is not a room. /rooms shows which are.");
                return;
            }

            var parts = args.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);

            if (parts.Length < 2)
            {
                Console.WriteLine("Syntax: /pm <nick> <text>");
                return;
            }

            if (!room.Occupants.ContainsKey(parts[0]))
            {
                Console.WriteLine($"  Nobody called {parts[0]} is in {GetShortJid(room.Address)}. " +
                                   "/rooms shows who is.");
                return;
            }

            if (await _client!.SendRoomPrivateMessageAsync(room.Address, parts[0], parts[1]) is not String sentAs)
            {
                Console.WriteLine("  Not in that room.");
                return;
            }

            Console.ForegroundColor = ConsoleColor.Magenta;
            Console.WriteLine($"  (privately) to {parts[0]}: {parts[1]}");
            Console.ResetColor();

            var to = JID.Parse($"{room.Address.Bare}/{parts[0]}");

            NoteOwnLine(to, sentAs);
            LogOwn(to, parts[1], ChatLogNotes.Of(sentAs, null, PrivatelyTo(to)));

        }

        private static async Task ProcessAskVoiceCommandAsync()
        {

            var room = CurrentRoom;

            if (room is null)
            {
                Console.WriteLine("This conversation is not a room. /rooms shows which are.");
                return;
            }

            if (!await _client!.RequestVoiceAsync(room.Address))
            {
                Console.WriteLine("  Not in that room.");
                return;
            }

            Console.WriteLine("  Asked. Nobody answers a voice request - if a moderator agrees, the");
            Console.WriteLine("  room says so by giving the role, and that turns up here as a line.");

        }

        /// <summary>
        /// XEP-0045, section 7.10: claims a nickname in this room.
        /// </summary>
        private static async Task ProcessHoldNickCommandAsync(String args)
        {

            var room = CurrentRoom;

            if (room is null)
            {
                Console.WriteLine("This conversation is not a room. /rooms shows which are.");
                return;
            }

            var wanted = args.Trim();

            if (wanted.Length == 0)
            {

                var held = await _client!.RoomNicknameAsync(room.Address);

                Console.WriteLine(held is null
                                      ? $"  {GetShortJid(room.Address)} will not say, which is what a room " +
                                         "that keeps no reservations answers."
                                      : held.Registered
                                            ? $"  Held here: {held.Nick ?? "a nickname the room will not name"}."
                                            : "  Nothing held here. /holdnick <name> claims one.");
                return;

            }

            if (!await _client!.ReserveRoomNicknameAsync(room.Address, wanted))
            {
                Console.WriteLine("  The room would not hold it. It may keep no reservations at all, " +
                                  "or somebody else may hold that name.");
                return;
            }

            Console.WriteLine($"  Held: {wanted}. Nobody else may enter under it - which is not the " +
                               "same as being in the room under it.");

        }

        /// <summary>
        /// Somebody in a room we moderate is asking to speak.
        /// </summary>
        /// <remarks>
        /// Written out because nothing else would show it: the request has no body
        /// and no status code, so before D133 it went past as an empty line or as
        /// nothing at all, and the person asking waited for an answer that no
        /// moderator knew was owed.
        ///
        /// The real address is shown beside the nickname where the room gave one.
        /// In a semi-anonymous room that is the whole of what a moderator has to
        /// decide on.
        /// </remarks>
        private static void HandleVoiceRequested(MucVoiceRequest Request)
        {

            using var scope = Output();

            Console.ForegroundColor = ConsoleColor.Yellow;
            Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] {Request.Nick ?? "somebody"} asks to speak in " +
                              GetShortJid(Request.Room) +
                              (Request.Jid is JID who ? $"  ({GetShortJid(who.Bare)})" : ""));
            Console.ResetColor();

            Console.ForegroundColor = ConsoleColor.DarkGray;
            Console.WriteLine($"  /grantvoice {Request.Nick} - or /denyvoice {Request.Nick}");
            Console.ResetColor();

            lock (_voiceLock)
                _voiceRequests[Request.Nick ?? ""] = Request;

        }

        /// <summary>
        /// A moderator's yes or no to a request that arrived earlier.
        /// </summary>
        /// <remarks>
        /// Kept by nickname rather than answered on the spot, because a moderator
        /// is not usually at the keyboard when the request arrives - and the form
        /// has to go back whole, so the request itself is what is kept and not a
        /// note about it.
        /// </remarks>
        private static async Task ProcessVoiceAnswerCommandAsync(String args, Boolean allow)
        {

            var nick = args.Trim();

            if (nick.Length == 0)
            {
                Console.WriteLine($"Syntax: /{(allow ? "grantvoice" : "denyvoice")} <nick>");
                return;
            }

            MucVoiceRequest? request;

            lock (_voiceLock)
                _voiceRequests.TryGetValue(nick, out request);

            if (request is null)
            {
                Console.WriteLine($"  Nobody called {nick} has asked to speak in this session.");
                return;
            }

            if (!await _client!.AnswerVoiceRequestAsync(request, allow))
            {
                Console.WriteLine("  Not in that room any more.");
                return;
            }

            lock (_voiceLock)
                _voiceRequests.Remove(nick);

            Console.WriteLine(allow
                                  ? $"  {nick} may speak."
                                  : $"  {nick} was refused. They are told by nothing changing, which " +
                                     "is the best a room can do here.");

        }

        private static async Task ProcessDestroyRoomCommandAsync(String args)
        {

            var room = CurrentRoom;

            if (room is null)
            {
                Console.WriteLine("This conversation is not a room. /rooms shows which are.");
                return;
            }

            var parts      = args.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
            var alternate  = parts.Length > 0 ? JID.TryParse(parts[0]) : null;
            var reason     = parts.Length > 1 ? parts[1] : null;

            if (parts.Length > 0 && alternate is null)
            {
                Console.WriteLine($"  '{parts[0]}' is not an address. Usage: /destroyroom [elsewhere@service] [reason]");
                return;
            }

            Console.WriteLine($"  This takes {GetShortJid(room.Address)} down for everybody in it, for good.");

            if (alternate is JID goingTo)
                Console.WriteLine($"  They will be sent to {GetShortJid(goingTo)}.");
            else
                Console.WriteLine( "  Nobody will be told where to go instead - name an address to say.");

            if (!Confirm("  Go ahead? [y/N] "))
            {
                Console.WriteLine("  Left standing.");
                return;
            }

            if (!await _client!.DestroyRoomAsync(room.Address, reason, alternate))
            {
                Console.WriteLine("  The service would not do it. Only an owner may destroy a room, " +
                                  "and being in it is not the same as owning it.");
                return;
            }

            Console.WriteLine("  Gone.");

        }

        /// <summary>
        /// XEP-0045, section 9.5: who is on one of this room's lists.
        /// </summary>
        /// <remarks>
        /// Says nothing and says it plainly when there is nobody, because "no
        /// members" and "this room will not tell you" are different answers and the
        /// second one is the more useful of the two.
        /// </remarks>
        private static async Task ProcessRoomAffiliationsCommandAsync(String args)
        {

            var room = CurrentRoom;

            if (room is null)
            {
                Console.WriteLine("This conversation is not a room. /rooms shows which are.");
                return;
            }

            var wanted = args.Trim().ToLowerInvariant() switch {
                             "owner"   or "owners"   => MucAffiliation.Owner,
                             "admin"   or "admins"   => MucAffiliation.Admin,
                             "outcast" or "banned"   => MucAffiliation.Outcast,
                             ""        or "member"
                                       or "members"  => MucAffiliation.Member,
                             _                       => (MucAffiliation?) null
                         };

            if (wanted is null)
            {
                Console.WriteLine("  Usage: /affiliations [members|admins|owners|banned]");
                return;
            }

            var list = await _client!.RoomAffiliationsAsync(room.Address, wanted.Value);

            if (list is null)
            {
                Console.WriteLine($"  {GetShortJid(room.Address)} would not say. Only somebody entitled " +
                                   "to administer a room may ask it who is on its lists.");
                return;
            }

            if (list.Count == 0)
            {
                Console.WriteLine($"  Nobody is {wanted.Value.AsText()} of {GetShortJid(room.Address)}.");
                return;
            }

            Console.WriteLine($"  {wanted.Value.AsText()} of {GetShortJid(room.Address)}:");

            foreach (var entry in list)
                Console.WriteLine($"    {GetShortJid(entry.Jid)}" +
                                  (entry.Nick   is not null ? $"  ({entry.Nick})" : "") +
                                  (entry.Reason is not null ? $"  - {entry.Reason}" : ""));

        }

        /// <summary>
        /// The room was taken down under us.
        /// </summary>
        /// <remarks>
        /// Written out rather than left to the departure line, because it is not a
        /// departure: nobody left, and where everybody is meant to go instead
        /// arrives with it and exists nowhere else.
        /// </remarks>
        private static void HandleRoomDestroyed(MucRoomDestroyed Destroyed)
        {

            _roomsToReturnTo.PutOut(Destroyed.Room, $"{Destroyed.Room.Bare} has been taken down");

            using var scope = Output();

            WriteWarning($"{GetShortJid(Destroyed.Room)} has been taken down" +
                         (Destroyed.Reason is not null ? $": {DisplayText.Line(Destroyed.Reason)}" : "."));

            if (Destroyed.Alternate is JID goingTo)
            {
                Console.ForegroundColor = ConsoleColor.DarkGray;
                Console.WriteLine($"  Everybody was sent to {GetShortJid(goingTo)}" +
                                  (Destroyed.Password is not null ? "  (it wants a password)" : "") +
                                  $" - /join {goingTo} to follow.");
                Console.ResetColor();
            }

        }

        private static async Task ProcessRoomEncryptCommandAsync()
        {

            var room = CurrentRoom;

            if (room is null)
            {
                Console.WriteLine("This conversation is not a room. /rooms shows which are.");
                return;
            }

            if (room.IsNonAnonymous)
            {
                Console.WriteLine($"  {GetShortJid(room.Address)} already shows everybody's real address.");
                Console.WriteLine(_client!.CannotEncryptInRoom(room.Address) is String open
                                      ? $"  Still not encryptable: {open}"
                                      : "  Encrypted from here on.");
                return;
            }

            Console.WriteLine($"  This makes {GetShortJid(room.Address)} non-anonymous: everybody in it");
            Console.WriteLine( "  will be able to see who everybody else really is, from now on.");

            if (!Confirm("  Go ahead? [y/N] "))
            {
                Console.WriteLine("  Left as it was.");
                return;
            }

            if (!await _client!.MakeRoomNonAnonymousAsync(room.Address))
            {
                Console.WriteLine("  The service would not do it. Only an owner may configure a room, " +
                                  "and not every service offers the setting.");
                return;
            }

            Console.WriteLine("  Done. Whoever comes in from now on can be encrypted to;");
            Console.WriteLine("  whoever is already here stays nameless until they say something,");
            Console.WriteLine("  because a service need not announce them again.");

        }

        /// <summary>
        /// The rooms and who is in them.
        /// </summary>
        private static void ShowRooms()
        {

            var rooms    = _client?.Rooms;
            var outside  = _roomsToReturnTo.Outside;

            foreach (var visit in outside)
                Console.WriteLine($"{visit.Room}  as '{visit.Nick}'  ({(visit.PutOut  is not null ? "not in it any more" :
                                                                           visit.GivenUp is not null ? $"not back in: {visit.GivenUp}" :
                                                                                                       "not back in yet")})");

            if (rooms is null || rooms.Count == 0)
            {

                if (outside.Count > 0)
                    return;

                Console.WriteLine("In no room. /join <room@service> [nick]");
                return;
            }

            foreach (var room in rooms.Values.Where(room => outside.All(visit => visit.Room != room.Address)))
            {

                Console.ForegroundColor = ConsoleColor.Cyan;
                Console.WriteLine($"{GetShortJid(room.Address)}  as '{room.Nick}'  ({room.State})");
                Console.ResetColor();

                if (room.Subject is not null)
                    Console.WriteLine($"  Subject: {room.Subject}");

                foreach (var occupant in room.Occupants.Values.OrderBy(o => o.Nick, StringComparer.Ordinal))
                    Console.WriteLine($"  {(occupant.Nick == room.Nick ? "*" : " ")} {occupant.Nick,-20} " +
                                      $"{occupant.Affiliation.AsText(),-8} {occupant.Role.AsText()}" +

                                      // Usually there is none: a room is
                                      // semi-anonymous by default and tells nobody
                                      // who anybody really is.
                                      (occupant.RealJid is not null ? $"  {occupant.RealJid}" : ""));

            }

        }

        /// <summary>
        /// XEP-0045: takes a different name in the current room.
        /// </summary>
        private static async Task ProcessNickCommandAsync(String args)
        {

            var room = CurrentRoom;

            if (room is null)
            {
                Console.WriteLine("This conversation is not a room.");
                return;
            }

            if (args.Length == 0)
            {
                Console.WriteLine($"In {GetShortJid(room.Address)} you are '{room.Nick}'. Syntax: /nick <name>");
                return;
            }

            // Whether it works is the room's decision, and the answer arrives as a
            // presence rather than as a result - so nothing is reported here.
            await _client!.ChangeRoomNickAsync(room.Address, args);

        }

        /// <summary>
        /// XEP-0045: sets the subject of the current room.
        /// </summary>
        private static async Task ProcessTopicCommandAsync(String args)
        {

            var room = CurrentRoom;

            if (room is null)
            {
                Console.WriteLine("This conversation is not a room.");
                return;
            }

            if (args.Length == 0)
            {
                Console.WriteLine(room.Subject is null
                                      ? "That room has no subject."
                                      : $"Subject: {room.Subject}");
                return;
            }

            await _client!.SetRoomSubjectAsync(room.Address, args);

        }

        /// <summary>
        /// XEP-0045, section 7.8.1: asks somebody into the current room.
        /// </summary>
        private static async Task ProcessInviteCommandAsync(String args)
        {

            var room = CurrentRoom;

            if (room is null)
            {
                Console.WriteLine("This conversation is not a room.");
                return;
            }

            var parts = args.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);

            if (parts.Length == 0 || !JID.TryParse(parts[0], out var who))
            {
                Console.WriteLine("Syntax: /invite <jid> [reason]");
                return;
            }

            await _client!.InviteToRoomAsync(room.Address, who,
                                             parts.Length > 1 ? parts[1] : null);

            Console.WriteLine($"  Asked {GetShortJid(who)} into {GetShortJid(room.Address)}");

        }

        /// <summary>
        /// XEP-0045, section 7.8.2: says no to an invitation that arrived.
        /// </summary>
        /// <remarks>
        /// Addressed to whoever asked and sent through the room - which is why the
        /// invitation had to be kept: the address to answer is in it and nowhere
        /// else.
        /// </remarks>
        private static async Task ProcessDeclineCommandAsync(String args)
        {

            var parts = args.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);

            if (parts.Length == 0)
            {

                Console.WriteLine(_invitations.Count == 0
                                      ? "No invitation is waiting."
                                      : "Syntax: /decline <room> [reason]");

                lock (_invitations)
                    foreach (var waiting in _invitations.Values)
                        Console.WriteLine($"  {GetShortJid(waiting.Room)}  from {NameOf(waiting)}");

                return;

            }

            MucInvitation? invitation;

            lock (_invitations)
                _invitations.TryGetValue(JID.TryParse(parts[0], out var named)
                                             ? named.Bare.ToString()
                                             : parts[0],
                                         out invitation);

            if (invitation is null)
            {
                Console.WriteLine($"No invitation from {parts[0]} is waiting.");
                return;
            }

            await _client!.DeclineInvitationAsync(invitation.Room, invitation.From,
                                                  parts.Length > 1 ? parts[1] : null);

            lock (_invitations)
                _invitations.Remove(invitation.Room.ToString());

            Console.WriteLine($"  Declined {GetShortJid(invitation.Room)}");

        }

        /// <summary>
        /// XEP-0045, section 9.2: throws somebody out for this visit.
        /// </summary>
        private static async Task ProcessKickCommandAsync(String args)
        {

            var room = CurrentRoom;

            if (room is null)
            {
                Console.WriteLine("This conversation is not a room.");
                return;
            }

            var parts = args.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);

            if (parts.Length == 0)
            {
                Console.WriteLine("Syntax: /kick <nick> [reason]");
                return;
            }

            var done = await _client!.KickFromRoomAsync(room.Address, parts[0],
                                                        parts.Length > 1 ? parts[1] : null);

            // Not being a moderator is the ordinary case, not an exception - and a
            // console that reports success for a refusal leaves somebody standing
            // in the room while the screen says otherwise.
            Console.WriteLine(done
                                  ? $"  Kicked {parts[0]} out of {GetShortJid(room.Address)}"
                                  : $"  {room.Address} refused. Moderators may kick; " +
                                    $"here you are {room.Me?.Role.AsText() ?? "nothing"}.");

        }

        /// <summary>
        /// XEP-0045, section 9.1: keeps somebody out for good.
        /// </summary>
        /// <remarks>
        /// <b>Takes a nickname and needs an address.</b> A ban names the real
        /// address, because an affiliation outlives the visit and a nickname
        /// identifies nobody outside it - but a person watching a room knows
        /// nicknames and nothing else. So the nickname is looked up, and when the
        /// room never gave the address the answer says exactly that rather than
        /// "refused": it is not a permission that is missing, it is a name.
        /// </remarks>
        private static async Task ProcessBanCommandAsync(String args)
        {

            var room = CurrentRoom;

            if (room is null)
            {
                Console.WriteLine("This conversation is not a room.");
                return;
            }

            var parts = args.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);

            if (parts.Length == 0)
            {
                Console.WriteLine("Syntax: /ban <nick> [reason]");
                return;
            }

            if (!room.Occupants.TryGetValue(parts[0], out var occupant))
            {
                Console.WriteLine($"Nobody called '{parts[0]}' is in {GetShortJid(room.Address)}.");
                return;
            }

            if (occupant.RealJid is null)
            {
                Console.WriteLine($"This room does not say who '{parts[0]}' really is, and a ban has " +
                                  "to name somebody who exists outside it. /kick works.");
                return;
            }

            var done = await _client!.BanFromRoomAsync(room.Address, occupant.RealJid.Value,
                                                       parts.Length > 1 ? parts[1] : null);

            Console.WriteLine(done
                                  ? $"  Banned {parts[0]} ({occupant.RealJid}) from {GetShortJid(room.Address)}"
                                  : $"  {room.Address} refused. Admins may ban; " +
                                    $"here you are {room.Me?.Affiliation.AsText() ?? "nothing"}.");

        }

        /// <summary>
        /// XEP-0045, section 8.3 and 8.4: gives somebody the voice in a moderated
        /// room, or takes it away.
        /// </summary>
        private static async Task ProcessVoiceCommandAsync(String args)
        {

            var room = CurrentRoom;

            if (room is null)
            {
                Console.WriteLine("This conversation is not a room.");
                return;
            }

            var parts = args.Split(' ', StringSplitOptions.RemoveEmptyEntries);

            if (parts.Length < 2 || parts[1] is not ("on" or "off"))
            {
                Console.WriteLine("Syntax: /voice <nick> on|off");
                return;
            }

            var role = parts[1] == "on" ? MucRole.Participant : MucRole.Visitor;
            var done = await _client!.SetRoomRoleAsync(room.Address, parts[0], role);

            Console.WriteLine(done
                                  ? $"  {parts[0]} is now {role.AsText()}"
                                  : $"  {room.Address} refused.");

        }

        /// <summary>
        /// What to call whoever sent an invitation.
        /// </summary>
        /// <remarks>
        /// <b>One of two shapes, and both were measured on real services.</b>
        /// ejabberd names the inviter by their real address, as the specification's
        /// example does; Prosody by their address in the room, which says who asked
        /// without saying who that is. Printing the second one whole would show a
        /// room where a person belongs.
        /// </remarks>
        private static String NameOf(MucInvitation Invitation)

            => Invitation.FromAnOccupantAddress
                   ? $"{Invitation.From.Resourcepart} (in the room)"
                   : GetShortJid(Invitation.From.Bare);

        #endregion

        private static async Task ProcessStatusCommandAsync(string args)
        {

            var statusParts = args.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
            var show        = statusParts.Length > 0 ? statusParts[0] : null;
            var statusText  = statusParts.Length > 1 ? statusParts[1] : null;

            if (!XMPPClient.IsValidShow(show))
            {
                Console.WriteLine("Status has to be: available, away, chat, dnd, xa");
                return;
            }

            await _client!.SetPresenceAsync(show, statusText);
            Console.WriteLine($"Status: {show ?? "available"} {statusText ?? ""}");

        }

        private static async Task ProcessPingCommandAsync(string args, CancellationToken ct)
        {

            var target        = string.IsNullOrEmpty(args) ? null : args.Trim();
            var targetDisplay = target ?? "Server";

            Console.WriteLine($"[*] Ping to {targetDisplay}...");
            var rtt = await _client!.PingAsync(target is null ? null : JID.Parse(target), ct);

            Console.WriteLine(rtt.HasValue
                                  ? $"[+] Pong from {targetDisplay}: {rtt.Value.TotalMilliseconds:F1}ms"
                                  : $"[!] Timeout - no answer from {targetDisplay}");

        }

        private static async Task ProcessDiscoCommandAsync(string args, CancellationToken ct)
        {

            var parts = args.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);

            if (parts.Length == 0)
            {
                Console.WriteLine("Disco commands:");
                Console.WriteLine("  /disco info <jid>    query features");
                Console.WriteLine("  /disco items <jid>   query services/items");
                Console.WriteLine("  /disco server        query the server features");
                return;
            }

            var subCommand = parts[0].ToLower();
            var jid        = parts.Length > 1 ? parts[1] : _client!.Domain;

            switch (subCommand)
            {
                case "info":
                case "server":
                    if (subCommand == "server")
                        jid = _client!.Domain;

                    Console.WriteLine($"[*] Disco#info for {jid}...");
                    var info = await _client!.DiscoverInfoAsync(JID.Parse(jid), ct);

                    if (info != null)
                    {
                        Console.WriteLine("Identities:");
                        foreach (var id in info.Identities)
                            Console.WriteLine($"  {id}");

                        Console.WriteLine($"Features ({info.Features.Count}):");
                        foreach (var feature in info.Features.Take(20))
                            Console.WriteLine($"  {feature}");

                        if (info.Features.Count > 20)
                            Console.WriteLine($"  ... and {info.Features.Count - 20} more");
                    }
                    else
                    {
                        Console.WriteLine("[!] No answer or timeout");
                    }
                    break;

                case "items":
                    Console.WriteLine($"[*] Disco#items for {jid}...");
                    var items = await _client!.DiscoverItemsAsync(JID.Parse(jid), ct);

                    if (items != null)
                    {
                        Console.WriteLine($"Items ({items.Items.Count}):");
                        foreach (var item in items.Items)
                            Console.WriteLine($"  {item}");
                    }
                    else
                    {
                        Console.WriteLine("[!] No answer or timeout");
                    }
                    break;

                default:
                    Console.WriteLine($"Unknown disco command: {subCommand}");
                    break;
            }

        }

        private static async Task ProcessMarkCommandAsync(string args)
        {

            var parts = args.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);

            if (parts.Length == 0)
            {
                Console.WriteLine("Usage: /mark <received|displayed|ack> [message-id]");
                Console.WriteLine("       /mark displayed (for the last message to the current recipient)");
                return;
            }

            var markerType = parts[0].ToLower() switch
            {
                "received" or "r"               => ChatMarkerType.Received,
                "displayed" or "d" or "read"    => ChatMarkerType.Displayed,
                "acknowledged" or "ack" or "a"  => ChatMarkerType.Acknowledged,
                _                               => (ChatMarkerType?) null
            };

            if (!markerType.HasValue)
            {
                Console.WriteLine($"[!] Unknown marker type: {parts[0]}");
                return;
            }

            if (_client!.CurrentChatPartner == null)
            {
                Console.WriteLine("No recipient set. Use /to <jid>");
                return;
            }

            var messageId = parts.Length > 1 ? parts[1] : null;
            var marked    = await _client.SendMarkerAsync(markerType.Value, messageId);

            Console.WriteLine(marked == null
                                  ? "[!] No message id given and no last message known"
                                  : $"[+] {ChatMarkers.GetSymbol(markerType.Value)} marker sent");

        }

        /// <summary>
        /// XEP-0384: <c>/omemo on</c>, <c>/omemo fingerprints</c>,
        /// <c>/omemo trust &lt;jid&gt; &lt;device&gt;</c>,
        /// <c>/omemo off &lt;jid&gt;</c> and
        /// <c>/omemo on &lt;jid&gt; &lt;text&gt;</c>.
        /// </summary>
        private static async Task ProcessOmemoCommandAsync(String args)
        {

            var client  = _client!;
            var parts   = args.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
            var command = parts.Length > 0 ? parts[0].ToLowerInvariant() : "";

            switch (command)
            {

                case "on" when parts.Length == 1:
                {

                    if (!OpenOmemoStore(client))
                        return;

                    if (await client.EnableOmemoAsync(_omemoStore))
                    {
                        Console.WriteLine($"[+] OMEMO on. Device {client.Omemo!.Identity.DeviceId}");
                        Console.WriteLine($"    Own fingerprint: {Grouped(client.Omemo.Fingerprint)}");
                        Console.WriteLine($"    Store: {_omemoStore!.Path}");
                        Console.WriteLine("    The file is NOT encrypted - whoever reads it reads along.");
                    }
                    else
                        Console.WriteLine("[!] OMEMO could not be switched on - the server does not " +
                                          "accept the device list.");

                    return;

                }

                case "on" when parts.Length >= 3:
                {

                    if (!client.OmemoEnabled)
                    {
                        Console.WriteLine("[!] /omemo on first.");
                        return;
                    }

                    var sent = await client.SendEncryptedMessageAsync(JID.Parse(parts[1]), parts[2]);

                    // XEP-0424: the last line said to them, and encrypted, so that
                    // /unsay takes it back encrypted too. Only a line that went:
                    // what nobody can read is not sent and has no id, and noting
                    // that would put nothing in the place of the last line that
                    // did go out - the one /unsay is then asked about.
                    if (sent.MessageId is not null)
                    {
                        var recipient = JID.Parse(parts[1]);
                        NoteOwnLine(recipient, sent.MessageId, Encrypted: true);
                        LogOwn(recipient, parts[2], ChatLogNotes.Of(sent.MessageId, null, PrivatelyTo(recipient), "encrypted"));
                    }

                    // Readable is kept apart from an empty Skipped on purpose. One
                    // device of four missing is a message that arrived; none of
                    // three is a message nobody could open, and that one does not
                    // go out at all - which is what writing to somebody who does
                    // not do OMEMO, or only the older one, looks like. It used to
                    // be reported as "encrypted, but no device can read it", from
                    // when the library still put it on the wire.
                    Console.WriteLine(sent.Readable
                                          ? $"[→] encrypted to {parts[1]}"
                                          : NotSentEncrypted(sent, parts[1]));

                    // Whoever cannot read along is named. A sender who does not
                    // learn of it takes their conversation for held.
                    foreach (var u in sent.Skipped)
                        Console.WriteLine($"    ✗ {u.Jid}/{u.DeviceId}: {u.Reason}");

                    return;

                }

                // For one person and for this session. The keys stay, and so does
                // what arrives encrypted.
                case "off" when parts.Length == 2:
                {
                    var person = JID.Parse(parts[1]).Bare;
                    _linesToOnePerson.LetGoInTheClear(person);
                    Console.WriteLine($"[*] Lines to {person} go in the clear until this console ends, or /omemo on {person}");
                    return;
                }

                case "on" when parts.Length == 2:
                {

                    if (!client.OmemoEnabled)
                    {
                        Console.WriteLine("[!] /omemo on first.");
                        return;
                    }

                    var person = JID.Parse(parts[1]).Bare;
                    _linesToOnePerson.EncryptAgain(person);
                    Console.WriteLine($"[*] Lines to {person} go encrypted where they have OMEMO.");
                    return;

                }

                case "fingerprints" or "fp":
                {

                    if (!client.OmemoEnabled)
                    {
                        Console.WriteLine("[!] /omemo on first.");
                        return;
                    }

                    Console.WriteLine($"Own fingerprint ({client.Omemo!.Identity.DeviceId}):");
                    Console.WriteLine($"  {Grouped(client.Omemo.Fingerprint)}");

                    var known = client.Omemo.KnownDevices();

                    if (known.Count == 0)
                    {
                        Console.WriteLine("Known devices: none yet.");
                        return;
                    }

                    Console.WriteLine("Known devices:");

                    foreach (var d in known.OrderBy(d => d.BareJid).ThenBy(d => d.DeviceId))
                        Console.WriteLine($"  {Symbol(d.Trust)} {d.BareJid}/{d.DeviceId}\n" +
                                          $"      {Grouped(d.Fingerprint)}");

                    Console.WriteLine("\n  ✓ confirmed   ? undecided   ✗ refused");
                    Console.WriteLine("  Compare the fingerprint over another way, not here.");

                    return;

                }

                case "trust" or "distrust" when parts.Length >= 3:
                {

                    if (!client.OmemoEnabled)
                    {
                        Console.WriteLine("[!] /omemo on first.");
                        return;
                    }

                    if (!UInt32.TryParse(parts[2], out var device))
                    {
                        Console.WriteLine("[!] The device id is a number.");
                        return;
                    }

                    var decision = command == "trust" ? OmemoTrust.Trusted : OmemoTrust.Distrusted;

                    Console.WriteLine(client.Omemo!.SetTrust(JID.Parse(parts[1]), device, decision)
                                          ? $"[*] {parts[1]}/{device}: {decision}"
                                          : "[!] This device is unknown - about a key one has never " +
                                            "seen no decision can be made.");

                    return;

                }

                default:
                    Console.WriteLine("/omemo on                        switch OMEMO on - lines go encrypted to whoever has it");
                    Console.WriteLine("/omemo on <jid> <text>           send encrypted, or not at all");
                    Console.WriteLine("/omemo off <jid>                 lines to them in the clear, for this session");
                    Console.WriteLine("/omemo on <jid>                  and encrypted again");
                    Console.WriteLine("/omemo fingerprints              show the own and the known ones");
                    Console.WriteLine("/omemo trust <jid> <device>      confirm a device");
                    Console.WriteLine("/omemo distrust <jid> <device>   refuse a device");
                    return;

            }

        }

        /// <summary>
        /// Opens the keys of this account, where they are not open already.
        /// </summary>
        /// <returns>False when another console has them - which has been said then.</returns>
        /// <exception cref="InvalidDataException">
        /// When the file cannot be read. At the start that ends the program, and is
        /// meant to: connecting without the keys would have the server hand over
        /// what is waiting, once, to somebody who cannot read it.
        /// </exception>
        private static Boolean OpenOmemoStore(XMPPClient client)
        {

            if (_omemoStore is not null)
                return true;

            // Not beside the program any more, where every build configuration was
            // a device of its own - see OmemoStorePath.
            var file = OmemoStorePath.Prepare(client.BareJid.ToString(),
                                              OmemoStorePath.DataDirectory(),
                                              AppContext.BaseDirectory,
                                              out var movedFrom);

            if (movedFrom is not null)
                Console.WriteLine($"[*] The store was moved here from {movedFrom}");

            var claim = OmemoStorePath.Claim(file);

            if (claim is null)
            {
                Console.WriteLine("[!] OMEMO stays off: another console is using the keys of this account.");
                return false;
            }

            try
            {
                _omemoStore = new OmemoFileStore(file);
                _omemoClaim = claim;
                return true;
            }
            catch (Exception e) when (e is JsonException or InvalidDataException)
            {

                claim.Dispose();

                throw new InvalidDataException($"The OMEMO keys in {file} cannot be read. " +
                                                "Whoever moves that file away starts again as a new device.", e);

            }

        }

        /// <summary>
        /// XEP-0384: tells the others about this device, whose keys are in hand
        /// already. What goes wrong here costs the announcement and not the session.
        /// </summary>
        private static async Task AnnounceOmemoAsync(XMPPClient client, CancellationToken ct)
        {

            String? why = null;

            try
            {
                if (!await client.EnableOmemoAsync(_omemoStore, ct))
                    why = "the server does not accept the device list";
            }
            catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                why = e.Message;
            }

            Console.WriteLine(why is null
                                  ? $"[+] OMEMO on. Device {client.Omemo!.Identity.DeviceId}"
                                  : $"[!] OMEMO is on, but this device could not be announced: {why}\n" +
                                     "    /omemo on tries again.");

        }

        /// <summary>
        /// A fingerprint in groups of eight - that is how a human compares it
        /// without losing their place.
        /// </summary>
        private static String Grouped(String fingerprint)
            => String.Join(" ", Enumerable.Range(0, fingerprint.Length / 8)
                                          .Select(i => fingerprint.Substring(i * 8, 8)));

        /// <summary>
        /// What to say about an encrypted line that no device could have read.
        /// </summary>
        /// <remarks>
        /// <b>Not sent, and said so.</b> The library puts nothing on the wire that
        /// carries no key, so there is no message to describe - only why not, and
        /// the two reasons lead to different next steps. A contact shown to
        /// publish no device is written to in the clear or not at all; anything
        /// else - no answer, a key that changed, a device not trusted - is a
        /// reason to look before writing in the clear, not after.
        /// </remarks>
        private static String NotSentEncrypted(OmemoSent sent, String to)

            => sent.NoOmemoThere
                   ? $"[!] Not sent: {LinesToOnePerson.NoDeviceOf(JID.Parse(to))}"
                   : $"[!] Not sent: no device of {to} could be given a key.";

        private static String Symbol(OmemoTrust trust)
            => trust switch {
                   OmemoTrust.Trusted     => "✓",
                   OmemoTrust.Distrusted  => "✗",
                   _                      => "?"
               };

        /// <summary>
        /// XEP-0352: <c>/csi</c> shows the state, <c>/csi active|inactive</c>
        /// reports it to the server.
        /// </summary>
        private static async Task ProcessClientStateCommandAsync(string args)
        {

            var client = _client!;

            var wanted = args.Trim().ToLowerInvariant() switch {
                             "inactive" or "i" or "off"  => (bool?) false,
                             "active"   or "a" or "on"   => true,
                             _                           => null
                         };

            if (wanted is null)
            {

                Console.WriteLine("Client State Indication (XEP-0352):");
                Console.WriteLine($"  Announced by the server: {(client.SupportsClientStateIndication ? "yes" : "no")}");
                Console.WriteLine($"  State: {(client.IsActive ? "active" : "inactive")}");

                if (args.Trim().Length > 0)
                    Console.WriteLine("  Usage: /csi [active|inactive]");

                return;

            }

            if (!await client.SetActiveAsync(wanted.Value))
            {
                Console.WriteLine("[!] The server does not offer Client State Indication.");
                return;
            }

            Console.WriteLine(wanted.Value
                                  ? "[*] Active - the server sends everything again."
                                  : "[*] Inactive - the server holds back what can wait.");

        }

        private static async Task ProcessStreamManagementCommandAsync(string args)
        {

            var client = _client!;

            Console.WriteLine("Stream Management:");
            Console.WriteLine($"  Configured: {client.StreamManagementEnabled}");
            Console.WriteLine($"  Active: {client.StreamManagement?.IsEnabled == true}");

            if (client.StreamManagement?.IsEnabled == true)
            {
                var sm = client.StreamManagement;
                Console.WriteLine($"  Inbound: {sm.InboundCount}");
                Console.WriteLine($"  Outbound: {sm.OutboundCount}");
                Console.WriteLine($"  Unacknowledged: {sm.UnackedCount}");

                Console.WriteLine("[*] Requesting an ack...");
                await client.RequestAckAsync();
            }

            if (string.IsNullOrEmpty(args))
                return;

            switch (args.ToLower())
            {
                // A warning stood here that SM leads "to disconnects with some
                // servers (ejabberd)". The cause was our own faulty counting, not
                // the server; it is fixed and shown against Prosody 13. SM is the
                // default by now.
                case "on":
                    client.StreamManagementEnabled = true;
                    Console.WriteLine("[*] SM enabled (takes effect after a reconnect)");
                    break;

                case "off":
                    client.StreamManagementEnabled = false;
                    Console.WriteLine("[*] SM disabled (takes effect after a reconnect)");
                    break;
            }

        }

        private static void ProcessKeepaliveCommand(string args)
        {

            var client = _client!;

            Console.WriteLine("Keepalive status:");
            Console.WriteLine($"  Enabled: {client.KeepaliveEnabled}");
            Console.WriteLine($"  Interval: {client.KeepaliveInterval.TotalSeconds}s");
            Console.WriteLine($"  Method: {(client.StreamManagement?.IsEnabled == true ? "Stream Management <r/>" : "XEP-0199 Ping")}");

            if (string.IsNullOrEmpty(args))
                return;

            if (args.ToLower() is "off" or "0")
            {
                client.KeepaliveEnabled = false;
                Console.WriteLine("[*] Keepalive disabled");
            }
            else if (args.ToLower() is "on" or "1")
            {
                client.KeepaliveEnabled = true;
                Console.WriteLine("[*] Keepalive enabled (takes effect after a reconnect)");
            }
            else if (int.TryParse(args, out var seconds) && seconds > 0)
            {
                client.KeepaliveInterval = TimeSpan.FromSeconds(seconds);
                Console.WriteLine($"[*] Keepalive interval set to {seconds}s (takes effect after a reconnect)");
            }

        }

        private static async Task ProcessPubSubCommandAsync(string args)
        {

            var parts = args.Split(' ', StringSplitOptions.RemoveEmptyEntries);

            if (parts.Length == 0)
            {
                Console.WriteLine("PubSub commands:");
                Console.WriteLine("  /pubsub sub <node> [jid]     subscribe to a node");
                Console.WriteLine("  /pubsub unsub <node> [jid] [subid]  end a subscription");
                Console.WriteLine("  /pubsub subs                 own subscriptions with subid (what we know)");
                Console.WriteLine("  /pubsub sync [jid]           fetch the subscriptions from the service (what it says)");
                Console.WriteLine("  /pubsub opts <node> [subid]  options of the subscription");
                Console.WriteLine("  /pubsub deliver <node> <on|off> [subid]  delivery on/off");
                Console.WriteLine("  /pubsub pub <node> <id> <data>  publish an item");
                Console.WriteLine("  /pubsub get <node> [max]     fetch items");
                Console.WriteLine("  /pubsub create <node> [access]  create a node");
                Console.WriteLine("  /pubsub cfg <node>           node settings");
                Console.WriteLine("  /pubsub access <node> <open|presence|whitelist|roster>  change the access");
                Console.WriteLine("  /pubsub groups <node> [group...]  roster groups for 'roster' (empty: all)");
                Console.WriteLine("  /pubsub request <node> <jid> <yes|no>  answer a subscription request");
                Console.WriteLine("  /pubsub roles <node>         who is what at this node");
                Console.WriteLine("  /pubsub role <node> <jid> <role>  grant or take back a role");
                Console.WriteLine("  /pubsub subscribers <node>   who hangs on this node (alias: who)");
                Console.WriteLine("  /pubsub kick <node> <jid> [subid]  remove a subscriber (alias: remove)");
                Console.WriteLine("  /pubsub retract <node> <id>  take back a single item");
                Console.WriteLine("  /pubsub purge <node>         empty a node, keep the subscribers");
                Console.WriteLine("  /pubsub delete <node>        delete a node");
                Console.WriteLine();
                Console.WriteLine("  Without a <jid> the request goes to pubsub.<domain>. A PEP node");
                Console.WriteLine("  belongs to an account - then its bare JID stands there.");
                return;
            }

            var subCmd = parts[0].ToLower();
            var nodeId = parts.Length > 1 ? parts[1] : "";

            string[] nodeCommands = ["sub", "subscribe", "unsub", "unsubscribe",
                                     "pub", "publish", "get", "items", "create", "delete",
                                     "opts", "options", "deliver", "cfg", "nodecfg", "access",
                                     "roles", "affiliations", "role",
                                     "subscribers", "who", "kick", "remove",
                                     "purge", "empty", "retract", "undo",
                                     "groups", "rostergroups", "request", "authorize"];

            if (nodeCommands.Contains(subCmd) && string.IsNullOrEmpty(nodeId))
            {
                Console.WriteLine($"Syntax: /pubsub {subCmd} <node>");
                return;
            }

            switch (subCmd)
            {
                // A target can be given, because a PEP node belongs to an account
                // and not to the PubSub component of the domain.
                case "sub" or "subscribe":
                    var sub = await _client!.PubSubSubscribeAsync(nodeId, parts.Length > 2 ? JID.Parse(parts[2]) : null);
                    Console.WriteLine(sub is not null
                                          ? $"📢 Subscribed: {nodeId}" +
                                            (sub.SubId is not null ? $" (subid {sub.SubId})" : "")
                                          : $"⚠️ Not subscribed: {nodeId} - see the log");
                    break;

                case "unsub" or "unsubscribe":
                    Console.WriteLine(await _client!.PubSubUnsubscribeAsync(nodeId,
                                                                            parts.Length > 2 ? JID.Parse(parts[2]) : null,
                                                                            parts.Length > 3 ? parts[3] : null)
                                          ? $"🔕 Subscription ended: {nodeId}"
                                          : $"⚠️ Subscription not ended: {nodeId} - see the log");
                    break;

                // The target comes from the subscription itself: whoever has set
                // where they subscribed does not have to say it a second time.
                case "opts" or "options":
                    var options = await _client!.PubSubGetOptionsAsync(nodeId,
                                                                       subId: parts.Length > 2 ? parts[2] : null);
                    Console.WriteLine(options is not null
                                          ? $"⚙️ {nodeId}: delivery {(options.Deliver ? "on" : "off")}"
                                          : $"⚠️ Options not read: {nodeId} - see the log");
                    break;

                case "deliver":
                    if (parts.Length < 3 || parts[2].ToLower() is not ("on" or "off"))
                    {
                        Console.WriteLine("Syntax: /pubsub deliver <node> <on|off> [subid]");
                        return;
                    }
                    var on = parts[2].ToLower() == "on";
                    Console.WriteLine(await _client!.PubSubSetOptionsAsync(nodeId,
                                                                           new PubSubSubscriptionOptions(on),
                                                                           subId: parts.Length > 3 ? parts[3] : null)
                                          ? $"⚙️ {nodeId}: delivery {(on ? "on" : "off")}"
                                          : $"⚠️ Option not set: {nodeId} - see the log");
                    break;

                // Two different questions, so two commands: 'subs' shows what this
                // client believes it knows, 'sync' asks the service. After a
                // connection break the first is empty and the second the only way
                // back to the ids.
                case "sync":
                    var fetched = await _client!.PubSubGetSubscriptionsAsync(parts.Length > 1 ? JID.Parse(parts[1]) : null);

                    if (fetched is null)
                        Console.WriteLine("⚠️ Subscriptions not fetched - see the log");

                    else
                    {
                        Console.WriteLine($"🔄 {fetched.Count} subscription(s) taken over:");
                        foreach (var entry in fetched)
                            Console.WriteLine($"   {entry.NodeId}" +
                                              (entry.SubId is not null ? $" (subid {entry.SubId})" : ""));
                    }
                    break;

                // With several subscriptions to the same node the id is the only
                // thing telling them apart - whoever wants to unsubscribe has to be
                // able to look it up.
                case "subscriptions" or "subs":
                    var subs = _client!.Connection.PubSub!.Subscriptions;

                    if (subs.Count == 0)
                        Console.WriteLine("No subscriptions.");

                    else
                        foreach (var entry in subs)
                            Console.WriteLine($"   {entry.NodeId} at {entry.ServiceJid}" +
                                              (entry.SubId is not null ? $" (subid {entry.SubId})" : "") +
                                              // An applied-for one stands there too and says what it is:
                                              // without the state it would look like a granted one, and
                                              // the absent events would look like a mistake.
                                              (entry.State != PubSubSubscriptionState.Subscribed
                                                   ? $" - {entry.State.ToString().ToLower()}"
                                                   : ""));
                    break;

                case "pub" or "publish":
                    if (parts.Length < 4)
                    {
                        Console.WriteLine("Syntax: /pubsub pub <node> <itemId> <payload>");
                        return;
                    }
                    var itemId  = parts[2];
                    var payload = string.Join(' ', parts.Skip(3));
                    Console.WriteLine(await _client!.PubSubPublishAsync(nodeId, itemId, $"<data>{XmlEscaping.Escape(payload)}</data>")
                                          ? $"📤 Published: {nodeId}/{itemId}"
                                          : $"⚠️ Not published: {nodeId}/{itemId} - see the log");
                    break;

                case "get" or "items":
                    int? max = parts.Length > 2 && int.TryParse(parts[2], out var m) ? m : null;
                    var entries = await _client!.PubSubGetItemsAsync(nodeId, max);

                    if (entries is null)
                        Console.WriteLine($"⚠️ Not fetched: {nodeId} - see the log");

                    else
                    {
                        Console.WriteLine($"📥 {entries.Count} item(s) from {nodeId}:");
                        foreach (var entry in entries)
                            Console.WriteLine($"   {entry.Id}: {entry.Payload}");
                    }
                    break;

                // Create and configure in one go: two steps would have a gap in
                // which the node stands open.
                // The model names come from the same place as with 'access' and as
                // in the form. Two of them stood here fixed in the text -
                // everything else silently became 'open', and whoever wrote
                // 'whitelist' got an open node and a success message.
                case "create":

                    PubSubNodeConfiguration? access = null;

                    if (parts.Length > 2)
                    {

                        if (!PubSubNodeConfiguration.TryReadAccessModel(parts[2].ToLower(), out var newModel))
                        {
                            Console.WriteLine("Syntax: /pubsub create <node> [open|presence|whitelist|roster|authorize]");
                            return;
                        }

                        access = new PubSubNodeConfiguration(newModel);

                    }

                    Console.WriteLine(await _client!.PubSubCreateNodeAsync(nodeId, access)
                                          ? $"➕ Node created: {nodeId}" +
                                            (access is not null
                                                 ? $" ({PubSubNodeConfiguration.NameOf(access.AccessModel)})"
                                                 : "")
                                          : $"⚠️ Node not created: {nodeId} - see the log");
                    break;

                // Who is what at my node - and what am I elsewhere?
                case "roles" or "affiliations":
                    var atTheNode = await _client!.PubSubGetNodeAffiliationsAsync(nodeId);

                    if (atTheNode is null)
                        Console.WriteLine($"⚠️ Roles not read: {nodeId} - see the log");

                    else
                        foreach (var (who, role) in atTheNode)
                            Console.WriteLine($"   {who}: {PubSubAffiliations.NameOf(role)}");
                    break;

                case "role":
                    if (parts.Length < 4)
                    {
                        Console.WriteLine("Syntax: /pubsub role <node> <jid> <owner|publisher|member|outcast|none>");
                        return;
                    }

                    if (!PubSubAffiliations.TryRead(parts[3].ToLower(), out var wanted))
                    {
                        Console.WriteLine($"Unknown role: {parts[3]}");
                        return;
                    }

                    Console.WriteLine(await _client!.PubSubSetAffiliationAsync(nodeId, JID.Parse(parts[2]), wanted)
                                          ? $"👤 {parts[2]} is now {parts[3].ToLower()} at {nodeId}"
                                          : $"⚠️ Role not set: {nodeId} - see the log");
                    break;

                // The other direction from 'subs': there it says where this client
                // hangs - here who hangs on a node of one's own.
                case "subscribers" or "who":
                    var subscribers = await _client!.PubSubGetNodeSubscribersAsync(nodeId);

                    if (subscribers is null)
                        Console.WriteLine($"⚠️ Subscribers not read: {nodeId} - see the log");

                    else if (subscribers.Count == 0)
                        Console.WriteLine($"Nobody subscribes to {nodeId}.");

                    else
                        foreach (var (who, subId, state) in subscribers)
                            Console.WriteLine($"   {who}" +
                                              (subId is not null ? $" (subid {subId})" : "") +
                                              $": {state.ToString().ToLower()}");
                    break;

                case "kick" or "remove":
                    if (parts.Length < 3)
                    {
                        Console.WriteLine("Syntax: /pubsub kick <node> <jid> [subid]");
                        return;
                    }

                    var which = parts.Length > 3 ? parts[3] : null;

                    Console.WriteLine(await _client!.PubSubRemoveSubscriberAsync(nodeId, JID.Parse(parts[2]), which)
                                          ? $"🚪 {parts[2]} does not subscribe to {nodeId} any more" +
                                            (which is not null ? $" (subid {which})" : " (all subscriptions)")
                                          : $"⚠️ Subscriber not removed: {nodeId} - see the log");
                    break;

                case "cfg" or "nodecfg":
                    var node = await _client!.PubSubGetNodeConfigAsync(nodeId);
                    Console.WriteLine(node is not null
                                          ? $"⚙️ {nodeId}: access {PubSubNodeConfiguration.NameOf(node.AccessModel)}, " +
                                            $"{node.MaxItems} items, storage {(node.PersistItems ? "on" : "off")}"
                                          : $"⚠️ Node not read: {nodeId} - see the log");
                    break;

                // The names come from the same place that reads the form as well.
                // Before, two of them stood here fixed in the text - 'whitelist'
                // had existed since D82, and in the help text since D82, and this
                // command refused it.
                case "access":
                    if (parts.Length < 3 ||
                        !PubSubNodeConfiguration.TryReadAccessModel(parts[2].ToLower(), out var model))
                    {
                        Console.WriteLine("Syntax: /pubsub access <node> <open|presence|whitelist|roster>");
                        return;
                    }
                    var existing = await _client!.PubSubGetNodeConfigAsync(nodeId);

                    if (existing is null)
                    {
                        Console.WriteLine($"⚠️ Node not read: {nodeId} - see the log");
                        return;
                    }

                    // Build on the state that was read and not on the default:
                    // otherwise changing the access would reset the storage and the
                    // number of items along the way.
                    Console.WriteLine(await _client!.PubSubConfigureNodeAsync(nodeId,
                                                                              existing with { AccessModel = model })
                                          ? $"⚙️ {nodeId}: access {PubSubNodeConfiguration.NameOf(model)}"
                                          : $"⚠️ Node not configured: {nodeId} - see the log");
                    break;

                // Without groups the whole roster comes in with the access model
                // 'roster' - the command without further words sets exactly that.
                case "groups" or "rostergroups":
                    var before = await _client!.PubSubGetNodeConfigAsync(nodeId);

                    if (before is null)
                    {
                        Console.WriteLine($"⚠️ Node not read: {nodeId} - see the log");
                        return;
                    }

                    var allowed = parts.Skip(2).ToArray();

                    Console.WriteLine(await _client!.PubSubConfigureNodeAsync(nodeId,
                                                                              before with { RosterGroups = allowed })
                                          ? $"⚙️ {nodeId}: groups " +
                                            (allowed.Length == 0 ? "(all)" : String.Join(", ", allowed))
                                          : $"⚠️ Node not configured: {nodeId} - see the log");
                    break;

                case "delete":
                    Console.WriteLine(await _client!.PubSubDeleteNodeAsync(nodeId)
                                          ? $"➖ Node deleted: {nodeId}"
                                          : $"⚠️ Node not deleted: {nodeId} - see the log");
                    break;

                // XEP-0060, section 8.6.2: answer the pending application.
                case "request" or "authorize":
                    if (parts.Length < 4 || parts[3].ToLower() is not ("yes" or "no"))
                    {
                        Console.WriteLine("Syntax: /pubsub request <node> <jid> <yes|no>");

                        lock (_pendingRequests)
                            foreach (var pending in _pendingRequests)
                                Console.WriteLine($"   pending: {pending.SubscriberJid} for {pending.NodeId}");

                        return;
                    }

                    PubSubSubscribeAuthorization? sought;

                    lock (_pendingRequests)
                        sought = _pendingRequests.FirstOrDefault(
                                      a => a.NodeId == nodeId &&
                                           a.SubscriberJid.Equals(parts[2], StringComparison.OrdinalIgnoreCase));

                    if (sought is null)
                    {
                        Console.WriteLine($"No pending request from {parts[2]} for {nodeId}.");
                        return;
                    }

                    var yes = parts[3].ToLower() == "yes";

                    await _client!.PubSubAnswerSubscriptionRequestAsync(sought, yes, _client.BareJid);

                    lock (_pendingRequests)
                        _pendingRequests.Remove(sought);

                    Console.WriteLine(yes
                                          ? $"✅ {sought.SubscriberJid} subscribes to {nodeId}"
                                          : $"🚪 {sought.SubscriberJid} stays outside");
                    break;

                // A single item instead of all of them: 'retract' takes one back,
                // 'purge' all of them, 'delete' the whole node.
                case "retract" or "undo":
                    if (parts.Length < 3)
                    {
                        Console.WriteLine("Syntax: /pubsub retract <node> <itemId>");
                        return;
                    }
                    Console.WriteLine(await _client!.PubSubRetractAsync(nodeId, parts[2])
                                          ? $"🗑️ Retracted: {nodeId}/{parts[2]}"
                                          : $"⚠️ Not retracted: {nodeId}/{parts[2]} - see the log");
                    break;

                // The little brother of 'delete': the node stays, its content goes
                // - and the subscribers are kept for it.
                case "purge" or "empty":
                    Console.WriteLine(await _client!.PubSubPurgeNodeAsync(nodeId)
                                          ? $"🧹 Node emptied: {nodeId}"
                                          : $"⚠️ Node not emptied: {nodeId} - see the log");
                    break;

                default:
                    Console.WriteLine($"Unknown PubSub command: {subCmd}");
                    break;
            }

        }

        #endregion

        #region Roster display

        private static void PrintRoster(string filter)
        {

            var items = _client!.GetContacts(filter);

            if (items.Count == 0)
            {
                Console.WriteLine("No contacts found.");
                return;
            }

            Console.WriteLine($"\n╔═══ Contacts ({items.Count}) ═══");

            var grouped = items
                .SelectMany(i => i.Groups.DefaultIfEmpty("(No group)"), (item, group) => (item, group))
                .GroupBy(x => x.group)
                .OrderBy(g => g.Key);

            foreach (var group in grouped)
            {
                Console.ForegroundColor = ConsoleColor.Yellow;
                Console.WriteLine($"║ [{group.Key}]");
                Console.ResetColor();

                foreach (var (item, _) in group.DistinctBy(x => x.item.Jid))
                    Console.WriteLine($"║   {item}");
            }

            Console.WriteLine("╚" + new string('═', 30));

        }

        private static void PrintOnlineContacts()
        {

            var online = _client!.GetOnlineContacts().ToList();

            if (online.Count == 0)
            {
                Console.WriteLine("No contacts online.");
                return;
            }

            Console.WriteLine($"\n● Online ({online.Count}):");
            foreach (var item in online)
            {
                var status = !string.IsNullOrEmpty(item.PresenceStatus)
                                 ? $" - {item.PresenceStatus}"
                                 : "";
                Console.WriteLine($"  {item}{status}");
            }

        }

        private static async Task AddContactAsync(string args)
        {

            var parts = args.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0)
            {
                Console.WriteLine("Syntax: /add <jid> [name] [group1,group2,...]");
                return;
            }

            var jid    = parts[0];
            var name   = parts.Length > 1 ? parts[1] : null;
            var groups = parts.Length > 2
                             ? parts[2].Split(',', StringSplitOptions.RemoveEmptyEntries)
                             : null;

            await _client!.AddContactAsync(JID.Parse(jid), name, groups);
            Console.WriteLine($"Contact request sent to: {jid}");

        }

        private static void ShowContactInfo(string jid)
        {

            if (string.IsNullOrEmpty(jid))
            {
                Console.WriteLine("Syntax: /info <jid>");
                return;
            }

            var item = _client!.GetContact(JID.Parse(jid));
            if (item == null)
            {
                Console.WriteLine($"Contact not found: {jid}");
                return;
            }

            Console.WriteLine("\n╔═══ Contact info ═══");
            Console.WriteLine($"║ JID:          {item.Jid}");
            Console.WriteLine($"║ Name:         {item.Name ?? "(not set)"}");
            Console.WriteLine($"║ Subscription: {item.Subscription}");
            Console.WriteLine($"║ Groups:       {(item.Groups.Count > 0 ? string.Join(", ", item.Groups) : "(none)")}");
            Console.WriteLine($"║ Status:       {item.Presence}");
            if (!string.IsNullOrEmpty(item.PresenceStatus))
                Console.WriteLine($"║ Status text:  {DisplayText.Line(item.PresenceStatus)}");
            if (item.LastSeen != default)
                Console.WriteLine($"║ Last seen:    {item.LastSeen:yyyy-MM-dd HH:mm:ss}");
            Console.WriteLine("╚" + new string('═', 25));

        }

        private static void PrintGroups()
        {

            var groups = _client!.GetGroups().ToList();

            if (groups.Count == 0)
            {
                Console.WriteLine("No groups defined.");
                return;
            }

            Console.WriteLine("\nGroups:");
            foreach (var group in groups)
            {
                var count = _client.GetContactsByGroup(group).Count();
                Console.WriteLine($"  [{group}] - {count} contacts");
            }

        }

        private static void PrintPendingSubscriptions()
        {

            var pending = _client!.PendingSubscriptions;

            if (pending.Count == 0)
            {
                Console.WriteLine("No pending contact requests.");
                return;
            }

            Console.WriteLine("\n📩 Pending contact requests:");
            for (int i = 0; i < pending.Count; i++)
                Console.WriteLine($"  {i + 1}. {pending[i]}");

            Console.WriteLine("\nUse /accept <jid> or /deny <jid>");

        }

        private static void PrintOwnStatus()
        {

            var client = _client!;

            Console.WriteLine($"Logged in as: {client.FullJid}");
            Console.WriteLine($"Bare JID: {client.BareJid}");
            Console.WriteLine($"Status: {client.State}");
            if (client.CurrentChatPartner != null)
                Console.WriteLine($"Chatting with: {client.CurrentChatPartner}");
            Console.WriteLine($"Carbons: {(client.CarbonsEnabled ? "enabled" : "disabled")}");
            Console.WriteLine($"Stream Mgmt: {(client.StreamManagement?.IsEnabled == true ? "enabled" : "disabled")}");
            Console.WriteLine($"Keepalive: {(client.KeepaliveEnabled ? $"every {client.KeepaliveInterval.TotalSeconds}s" : "disabled")}");
            Console.WriteLine($"Reconnect: {(client.Connection.KeepReconnecting ? "until it is back" : $"up to {client.Connection.MaxReconnectAttempts} attempts")}");
            Console.WriteLine($"Transport: WebSocket (RFC 7395) - {client.WebSocketUri}");

        }

        #endregion

        #region Event handlers (presentation)

        private static void HandleMessage(XMPPMessage message)
        {

            if (_roomLinesSeen.IsRepeated(message))
                return;

            // XEP-0424: our own line coming back out of a room carries the name
            // the room gave it, which is the only name a retraction may use
            // there. Recorded before anything is drawn, because it is about what
            // can be done with the line and not about showing it.
            //
            // Not for a retraction, which comes back the same way: /unsay would
            // then take back the taking back.
            var ourName = message.Type == MessageType.GroupChat &&
                          _client?.Room(message.From.Bare) is MucRoom itsRoom &&
                          message.From.Resourcepart == itsRoom.Nick;

            if (ourName && !message.IsRetraction && message.RetractableId is String name)
                _lastOwn[message.From.Bare.ToString()] = (name, MessageType.GroupChat, false);

            // Before it is drawn, all of this: whoever sees a message may answer it
            // at once, and /re then has to know it already.
            var peer  = message.FromBareJid.ToString();
            var text  = message.IsRetraction
                            ? TookBack(message.RetractsId)
                            : message.Text;

            var fromHere = ourName
                               ? _roomEchoes.Arrived(peer, message.IsFile ? null : text)
                               : null;

            // Out of the history of a room, our name proves nothing: somebody else
            // may have had it before we came.
            var ours = fromHere is not null ||
                       (ourName && !message.IsDelayed);

            // The timestamp of the message and not the one of this moment: a
            // message handed in late belongs in the log where it was said, which is
            // the whole point of XEP-0203.
            //
            // A file of ours by its name, which was known here and is not in what
            // came back.
            if (fromHere is { IsFile: true })
                _chatLog?.Media(peer, message.Timestamp, fromHere.Text, NoteFor(message));

            else
                LogMessage(peer,
                           message.Timestamp,
                           ours ? ChatLogKind.Outgoing : ChatLogKind.Incoming,
                           ours ? "me" : WhoSaid(message),
                           text,
                           NoteFor(message));

            // XEP-0461: what /re will answer - so not a line of our own coming back,
            // and not a retraction, which is nothing to answer. Apart from the log,
            // because a message that could not be answered - a room message without
            // a name of the room's - still belongs in that.
            if (!ours && !message.IsRetraction && message.ReplyableId is not null)
                lock (_lastFrom)
                    _lastFrom[peer] = message;

            using var scope = Output();

            // XEP-0424: somebody took something back. Written out as what it is
            // rather than as the fallback sentence it carries - that sentence is
            // for clients which cannot do this, and showing it here would be this
            // console pretending not to understand its own extension.
            if (message.IsRetraction)
            {

                Console.ForegroundColor = ConsoleColor.DarkYellow;
                Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] " +
                                  $"{WhoSaid(message)} took back what " +
                                  $"they said (\u21B6 {DisplayText.Line(message.RetractsId)})");
                Console.ResetColor();

                Console.ForegroundColor = ConsoleColor.DarkGray;
                Console.WriteLine("  A console cannot unwrite a line. What stands above it stands, " +
                                  "and this is the honest way to say so.");
                Console.ResetColor();

                return;

            }

            Console.ForegroundColor = ConsoleColor.Cyan;

            // A message handed in late gets its date along (XEP-0203): it can be
            // from yesterday, and a bare time of day would look like today.
            Console.Write(message.IsDelayed
                              ? $"[{message.Timestamp:dd.MM. HH:mm:ss}] "
                              : $"[{message.Timestamp:HH:mm:ss}] ");

            // XEP-0045, section 7.5: said to us alone, inside a room. Marked,
            // because it arrives from a room address like everything else the room
            // sends and would otherwise read as something said to everybody - and
            // whoever answers it believing that says out loud what was told to them
            // in confidence.
            if (message.IsRoomPrivate)
            {
                Console.ForegroundColor = ConsoleColor.Magenta;
                Console.Write("(privately) ");
            }

            Console.ForegroundColor = ConsoleColor.Green;
            Console.Write(WhoSaid(message));

            // XEP-0308: a console cannot take back what has been written - the
            // correction therefore appears as a line of its own and says that it is
            // one. That is more honest than keeping quiet about it: the receiver
            // sees both versions and knows which one holds.
            if (message.IsCorrection)
            {
                Console.ForegroundColor = ConsoleColor.DarkYellow;
                Console.Write(" ✎");
                Console.ForegroundColor = ConsoleColor.Green;
            }

            // XEP-0461: an answer says which message it is about.
            if (message.IsReply)
            {
                Console.ForegroundColor = ConsoleColor.DarkYellow;
                Console.Write(" ↩");
                Console.ForegroundColor = ConsoleColor.Green;
            }

            Console.Write(": ");
            Console.ResetColor();

            // XEP-0428: the quoted lines are in the body for the benefit of clients
            // that cannot follow the reference. This one can, so they are shown as
            // what they are - dimmed, above the answer - instead of twice in the
            // same colour as the sentence somebody actually wrote.
            if (message.Quote is String quoted)
            {

                Console.WriteLine();
                Console.ForegroundColor = ConsoleColor.DarkGray;

                foreach (var line in quoted.TrimEnd('\n').Split('\n'))
                    Console.WriteLine($"           {DisplayText.Line(line)}");

                Console.ResetColor();
                Console.Write("           ");

            }

            // XEP-0066: a message about a file, said as such rather than shown as
            // the address it is. The body of such a message *is* the URL - which is
            // right, and is what a client that has never heard of the extension
            // needs - but this one has heard of it.
            if (message.FileUrl is Uri file)
            {

                Console.ForegroundColor = ConsoleColor.Magenta;
                Console.Write(AesGcmUrl.IsAesGcmUrl(file) ? "[encrypted file] " : "[file] ");
                Console.ResetColor();

                // The address without the key. It unlocks nothing that is not
                // already on this screen, and a key that need not be shown should
                // not be: a terminal is copied, pasted into a bug report, sent on.
                Console.Write(AesGcmUrl.IsAesGcmUrl(file)
                                  ? AesGcmUrl.ToHttps(file).AbsoluteUri
                                  : file.AbsoluteUri);

            }

            else
                Console.Write(DisplayText.Message(message.Text));

            if (message.IsDelayed)
            {
                Console.ForegroundColor = ConsoleColor.DarkGray;
                Console.Write("  (handed in late)");
                Console.ResetColor();
            }

            Console.WriteLine();

        }


        /// <summary>
        /// XEP-0084: somebody's picture changed, or came down.
        /// </summary>
        /// <remarks>
        /// <b>A note and not a fetch.</b> What arrives is a few bytes saying what
        /// the picture is; getting the picture is a second round trip, and doing it
        /// unasked would mean every contact who changes their avatar decides that
        /// this machine downloads something. <c>/avatar &lt;jid&gt;</c> is how one
        /// asks.
        ///
        /// An empty list is a removal and says so. It is not the same as never
        /// having heard of a picture, and a line that said nothing would lose the
        /// distinction the library goes to some trouble to keep.
        /// </remarks>
        private static void HandleAvatarChanged(JID who, IReadOnlyList<AvatarInfo> infos)
        {

            using var scope = Output();

            Console.ForegroundColor = ConsoleColor.DarkGray;

            Console.WriteLine(infos.Count == 0
                                  ? $"--- {GetShortJid(who.Bare)} took their picture down ---"
                                  : $"--- {GetShortJid(who.Bare)} has a new picture: {infos[0]} " +
                                     "(/avatar to fetch it) ---");

            Console.ResetColor();

        }

        /// <summary>
        /// XEP-0045: somebody wants us in a room.
        /// </summary>
        /// <remarks>
        /// Kept as well as shown: a refusal has to be addressed to whoever asked,
        /// and by the time anybody types <c>/decline</c> the stanza is gone.
        /// </remarks>
        private static void HandleInvitation(MucInvitation Invitation)
        {

            lock (_invitations)
                _invitations[Invitation.Room.ToString()] = Invitation;

            using var scope = Output();

            Console.ForegroundColor = ConsoleColor.Cyan;
            Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] {NameOf(Invitation)} asks you into " +
                              GetShortJid(Invitation.Room) +
                              (Invitation.Reason is not null ? $": {DisplayText.Line(Invitation.Reason)}" : ""));
            Console.ResetColor();

            Console.ForegroundColor = ConsoleColor.DarkGray;

            Console.WriteLine(Invitation.Password is not null

                                  // Without it an invitation into a protected room
                                  // is one nobody can act on - so it is passed on
                                  // rather than swallowed.
                                  ? $"           /join {Invitation.Room} - the room wants the password " +
                                    $"'{Invitation.Password}', which this console cannot send yet"

                                  : $"           /join {Invitation.Room}   or   /decline {Invitation.Room}");

            Console.ResetColor();

        }

        /// <summary>
        /// XEP-0045: somebody we asked is not coming.
        /// </summary>
        private static void HandleDecline(MucDecline Declined)
        {

            using var scope = Output();

            Console.ForegroundColor = ConsoleColor.DarkGray;
            Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] {GetShortJid(Declined.From.Bare)} is not coming to " +
                              GetShortJid(Declined.Room) +
                              (Declined.Reason is not null ? $": {DisplayText.Line(Declined.Reason)}" : ""));
            Console.ResetColor();

        }

        /// <summary>
        /// The room would not pass an invitation on.
        /// </summary>
        /// <remarks>
        /// Until D129 this line did not exist and neither did anything like it:
        /// <c>/invite</c> printed its cheerful confirmation, the refusal came back
        /// as an ordinary message error, and nothing here listened for those. So
        /// the person doing the inviting was told it worked and the person being
        /// invited was never told anything at all.
        /// </remarks>
        private static void HandleInviteRefused(MucInviteRefused Refusal)
        {

            using var scope = Output();

            WriteWarning($"{GetShortJid(Refusal.Room)} did not pass the invitation of " +
                         $"{GetShortJid(Refusal.Who)} on: {Refusal.Error.Condition}");

        }

        /// <summary>
        /// A line about a room rather than from somebody in it.
        /// </summary>
        private static void RoomNote(MucRoom room, String what)
        {

            using var scope = Output();

            Console.ForegroundColor = ConsoleColor.DarkGray;
            Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] {GetShortJid(room.Address)}: {what}");
            Console.ResetColor();

        }

        /// <summary>
        /// XEP-0045: what the room is about, or that it is about nothing any more.
        /// </summary>
        /// <remarks>
        /// A room sends its subject to everybody who comes in, and an empty one when
        /// it has none. Nobody removed anything then.
        /// </remarks>
        private static void HandleRoomSubject(MucRoom room, String subject)
        {

            if (subject.Length > 0)
            {
                _roomSubjects[room.Address.Bare] = subject;
                RoomNote(room, $"subject: {DisplayText.Line(subject)}");
            }

            else if (_roomSubjects.TryRemove(room.Address.Bare, out _))
                RoomNote(room, "the subject was removed");

        }

        /// <summary>
        /// XEP-0045: out of a room, by our own doing or not - see
        /// <see cref="RoomDeparture"/>.
        /// </summary>
        private static void HandleRoomLeft(MucRoom room, MucUserInfo? why)
        {

            // Whoever leaves with /part has forgotten the room before it answers.
            // Any other way out was not ours, and the next line would go to a room
            // we are not in.
            Boolean wasOurs;

            if (RoomDeparture.IsThrownOut(why))
                wasOurs = _roomsToReturnTo.PutOut(room.Address,
                                                  $"this console was {(why!.Has(MucStatus.Banned) ? "banned from"   :
                                                                       why. Has(MucStatus.Kicked) ? "kicked out of" :
                                                                                                    "removed from")} {room.Address}");

            // Usually the connection is about to go as well, and the next one begins
            // with going back. Where it does not, only the rooms were away.
            else
            {
                var now  = DateTime.Now;
                wasOurs  = _roomsToReturnTo.Lost(room.Address, now);
                _        = _roomsToReturnTo.ReturnLaterAsync(room.Address, now, _thisConnection);
            }

            using var scope = Output();

            var what = RoomDeparture.Describe(why, OnPurpose: !wasOurs);

            Console.ForegroundColor = what == "left" ? ConsoleColor.DarkGray : ConsoleColor.DarkYellow;
            Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] {what} {GetShortJid(room.Address)}" +
                              (why?.Reason is not null ? $" - {DisplayText.Line(why.Reason)}" : "") +
                              (why?.Actor  is not null ? $" (by {why.Actor})" : ""));
            Console.ResetColor();

        }

        /// <summary>
        /// What a message is called, and what it is besides its text.
        /// </summary>
        private static string NoteFor(XMPPMessage Message)
        {

            var notes = new List<string>(4);

            if (Message.IsCorrection)
                notes.Add($"corrects {ChatLogNotes.Quoted(Message.ReplacesId)}");

            if (Message.RepliesTo is not null)
                notes.Add($"answers {ChatLogNotes.Quoted(Message.RepliesTo.Id)}");

            // Said to us alone, in the file of a room everybody else in it could
            // have written to.
            if (Message.IsRoomPrivate)
                notes.Add("privately");

            if (Message.Decrypted)
                notes.Add("encrypted");

            if (Message.IsDelayed)
                notes.Add(Message.DelayedBy is null
                              ? "handed in late"
                              : $"handed in late by {Message.DelayedBy}");

            return Message.IsRetraction
                       ? ChatLogNotes.Join([Retraction, .. notes])
                       : ChatLogNotes.Of(Message.ReplyableId, Message.MessageId, [.. notes]);

        }

        private static void HandleChatState(JID from, ChatState state)
        {

            var shortFrom = GetShortJid(JID.Parse(from.ToString()));

            if (state == ChatState.Composing)
            {
                using var scope = Output();
                Console.ForegroundColor = ConsoleColor.DarkYellow;
                Console.WriteLine($"✏️ {shortFrom} is typing...");
                Console.ResetColor();
            }
            else if (state == ChatState.Paused)
            {
                using var scope = Output();
                Console.ForegroundColor = ConsoleColor.DarkGray;
                Console.WriteLine($"⏸️ {shortFrom} has stopped typing");
                Console.ResetColor();
            }

        }

        /// <summary>
        /// XEP-0384: a device that has written here before reports with a different
        /// identity key. Its message was refused, and this is the only place that
        /// says so.
        /// </summary>
        /// <remarks>
        /// <b>This is what blind trust was paid for.</b> Trusting a new device
        /// without a comparison - the default, and the only trust model that gets
        /// used - buys the first message against one promise: that a change
        /// afterwards is noticed. Until now this console took that trade and did not
        /// pay it. The event existed on the client, nothing listened, and a contact
        /// who had reinstalled simply stopped arriving, with no line anywhere saying
        /// why. A new installation and somebody pushing in between look exactly the
        /// same from here, which is why the message is refused and not merely
        /// marked - but a refusal nobody is told about is indistinguishable from the
        /// far side having gone quiet.
        ///
        /// Both fingerprints are printed, and in that order: the one on file is the
        /// one somebody may have compared over another channel, and it is what makes
        /// the second line worth reading at all.
        ///
        /// There is no way to accept the new key here, and no command for it either.
        /// Whoever wants the device back deletes the store, which loses every other
        /// comparison with it - that price is the honest one, and a one-key
        /// override that looks cheap would be the dishonest version of it.
        /// </remarks>
        private static void HandleIdentityChanged(OmemoIdentityChanged change)
        {

            using var scope = Output();

            Console.ForegroundColor = ConsoleColor.Red;
            Console.WriteLine($"[!] ⚠️ OMEMO: {GetShortJid(change.Jid)}/{change.DeviceId} reports with a " +
                              $"DIFFERENT identity key - its message was refused.");
            Console.ResetColor();

            Console.ForegroundColor = ConsoleColor.DarkGray;
            Console.WriteLine($"      on file: {Grouped(change.KnownFingerprint)}");
            Console.WriteLine($"      offered: {Grouped(change.OfferedFingerprint)}");
            Console.WriteLine( "      A new installation looks the same as somebody in between. Ask over");
            Console.WriteLine( "      another channel which it was; there is no way to accept it here.");
            Console.ResetColor();

        }

        private static void HandleReceipt(JID from, string messageId)
        {

            using var scope = Output();
            Console.ForegroundColor = ConsoleColor.DarkGreen;
            Console.WriteLine($"✓ Delivered to {GetShortJid(from)}");
            Console.ResetColor();

        }

        private static void HandleCarbon(CarbonMessage carbon)
        {

            // A carbon is the same conversation seen from another device, so it
            // belongs in the same file - under the far end, whichever direction it
            // went. What was written, as for any other message, and what it
            // answers beside it.
            LogMessage((carbon.IsSent ? carbon.OriginalTo : carbon.OriginalFrom).Bare.ToString(),
                       carbon.ReceivedAt,
                       carbon.IsSent ? ChatLogKind.Outgoing : ChatLogKind.Incoming,
                       carbon.IsSent ? "me" : GetShortJid(JID.Parse(carbon.OriginalFrom.ToString())),
                       carbon.RetractsId is null
                           ? carbon.Text
                           : TookBack(carbon.RetractsId),
                       carbon.RetractsId is null
                           ? ChatLogNotes.Of(carbon.MessageId, null,
                                             "carbon",
                                             carbon.ReplacesId is null ? null : $"corrects {ChatLogNotes.Quoted(carbon.ReplacesId)}",
                                             carbon.RepliesTo  is null ? null : $"answers {ChatLogNotes.Quoted(carbon.RepliesTo.Id)}")
                           : ChatLogNotes.Join("carbon", Retraction));

            var timestamp = DateTime.Now.ToString("HH:mm:ss");

            using var scope = Output();
            Console.ForegroundColor = ConsoleColor.Magenta;

            var colour = carbon.IsSent
                             ? ConsoleColor.DarkMagenta
                             : ConsoleColor.Magenta;

            if (carbon.IsSent)
            {
                // Sent by me on another device
                Console.Write($"[{timestamp}] ");
                Console.ForegroundColor = colour;
                Console.Write($"📤 Me → {GetShortJid(carbon.OriginalTo)}");
            }
            else
            {
                // Received on another device
                Console.Write($"[{timestamp}] ");
                Console.ForegroundColor = colour;
                Console.Write($"📥 {GetShortJid(carbon.OriginalFrom)} (Carbon)");
            }

            // XEP-0461: an answer written on another device is still an answer,
            // and since Ratatoskr 4b926ff a carbon says so.
            if (carbon.RepliesTo is not null)
            {
                Console.ForegroundColor = ConsoleColor.DarkYellow;
                Console.Write(" ↩");
                Console.ForegroundColor = colour;
            }

            Console.Write(": ");
            Console.ResetColor();

            // XEP-0428: the quoted lines dimmed above what was actually written,
            // as for a message that arrived here - instead of in the middle of the
            // line, in the colour of the words somebody wrote just now.
            if (carbon.Quote is String quoted)
            {

                Console.WriteLine();
                Console.ForegroundColor = ConsoleColor.DarkGray;

                foreach (var line in quoted.TrimEnd('\n').Split('\n'))
                    Console.WriteLine($"           {DisplayText.Line(line)}");

                Console.ResetColor();
                Console.Write("           ");

            }

            Console.WriteLine(carbon.Text is null ? "(no content)" : DisplayText.Message(carbon.Text));

        }

        private static void HandleChatMarker(ChatMarker marker)
        {

            using var scope = Output();
            var shortFrom = GetShortJid(JID.Parse(marker.From));
            var symbol    = ChatMarkers.GetSymbol(marker.Type);

            Console.ForegroundColor = ConsoleColor.DarkCyan;
            Console.WriteLine($"{symbol} {shortFrom}: {marker.Type} (Msg: {marker.MessageId[..Math.Min(12, marker.MessageId.Length)]}...)");
            Console.ResetColor();

        }

        private static void HandlePubSubEvent(PubSubEvent evt)
        {

            using var scope = Output();
            Console.ForegroundColor = ConsoleColor.Yellow;

            switch (evt.Type)
            {
                case PubSubEventType.Items:
                    Console.WriteLine($"📢 PubSub [{evt.NodeId}]: {evt.Items.Count} item(s)");
                    foreach (var item in evt.Items)
                        Console.WriteLine($"   - {DisplayText.Line(item.Id)}: {DisplayText.Line(item.Payload[..Math.Min(50, item.Payload.Length)])}...");
                    break;

                case PubSubEventType.Retract:
                    Console.WriteLine($"🗑️ PubSub [{evt.NodeId}]: item(s) removed: {string.Join(", ", evt.RetractedIds)}");
                    break;

                case PubSubEventType.Purge:
                    Console.WriteLine($"🧹 PubSub [{evt.NodeId}]: node emptied");
                    break;

                case PubSubEventType.Delete:
                    Console.WriteLine($"❌ PubSub [{evt.NodeId}]: node deleted");
                    break;

                // Ended unasked - and therefore the only event here that is about
                // something this client did not set off.
                case PubSubEventType.SubscriptionEnded:
                    Console.WriteLine($"🚪 PubSub [{evt.NodeId}]: subscription ended" +
                                      (evt.SubId is not null ? $" (subid {evt.SubId})" : ""));
                    break;

                // The late answer to a question of one's own.
                case PubSubEventType.SubscriptionApproved:
                    Console.WriteLine($"✅ PubSub [{evt.NodeId}]: subscription granted" +
                                      (evt.SubId is not null ? $" (subid {evt.SubId})" : ""));
                    break;
            }

            Console.ResetColor();

        }

        /// <summary>
        /// XEP-0060, section 8.6.1: somebody asks for a subscription.
        /// </summary>
        /// <remarks>
        /// Shown and not answered: whoever grants it is a human being. The pending
        /// application afterwards stands in <see cref="_pendingRequests"/> and
        /// waits for <c>/pubsub request</c>.
        /// </remarks>
        private static void HandlePubSubRequest(PubSubSubscribeAuthorization application)
        {

            lock (_pendingRequests)
                _pendingRequests.Add(application);

            using var scope = Output();

            Console.ForegroundColor = ConsoleColor.Yellow;
            Console.WriteLine($"🔔 {application.SubscriberJid} would like to subscribe to {application.NodeId}" +
                              (application.SubId is not null ? $" (subid {application.SubId})" : ""));
            Console.WriteLine($"   /pubsub request {application.NodeId} {application.SubscriberJid} <yes|no>");
            Console.ResetColor();

        }

        /// <summary>
        /// The applications nobody has answered yet.
        /// </summary>
        private static readonly List<PubSubSubscribeAuthorization> _pendingRequests = [];

        private static void HandlePresence(JID from, string type)
        {

            // Ignore our own presence
            if (JID.BareTextOf(from.ToString()) == _client!.BareJid.ToString())
                return;

            // Written before the display decides anything: /raw suppresses the line
            // on screen because the stanza is already there in full, but the chat
            // log is read later and by somebody who has no stream to look at. What
            // is on screen must not decide what is kept.
            //
            // The status text comes from the roster, which the connection has
            // already updated by the time this runs - the event itself carries only
            // the type.
            _chatLog?.Presence(JID.BareTextOf(from.ToString()),
                               DateTime.Now,
                               GetShortJid(JID.Parse(from.ToString())),
                               type,
                               _client.Roster.GetItem(JID.Parse(JID.BareTextOf(from.ToString())))?.PresenceStatus);

            if (_showRawXml) return; // in raw mode this is shown already

            using var scope = Output();
            Console.ForegroundColor = ConsoleColor.DarkGray;
            Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] {GetShortJid(JID.Parse(from.ToString()))} → {type}");
            Console.ResetColor();

        }

        private static void LogConnection(String? Text)
        {
            if (Text is not null)
                _chatLog?.System(DateTime.Now, Text);
        }

        private static void HandleError(string error)
        {

            LogConnection(_connectionNotes?.Failed(error));

            using var scope = Output();
            Console.ForegroundColor = ConsoleColor.Red;
            Console.WriteLine($"[!] {error}");
            Console.ResetColor();

        }

        private static void HandleRawXml(string xml)
        {

            if (!_showRawXml) return;

            using var scope = Output();
            Console.ForegroundColor = ConsoleColor.DarkMagenta;
            Console.WriteLine($"[XML] {xml.Trim()}");
            Console.ResetColor();

        }

        #endregion

        #region Output helpers

        private static void WriteSystemMessage(string message)
        {
            using var scope = Output();
            Console.ForegroundColor = ConsoleColor.Yellow;
            Console.WriteLine($"[*] {message}");
            Console.ResetColor();
        }

        private static void WriteWarning(string message)
        {
            using var scope = Output();
            Console.ForegroundColor = ConsoleColor.Red;
            Console.WriteLine($"[!] {message}");
            Console.ResetColor();
        }

        /// <summary>
        /// Opens an output scope: the line begun gives way, on leaving the prompt
        /// stands there again - and in between the console belongs to the caller
        /// alone.
        /// </summary>
        /// <remarks>
        /// Until D58 two separate calls stood here that every event handler had to
        /// put around its output itself: erase the line, write, draw the prompt
        /// back. Eleven times the same two lines, and whoever forgot one of them
        /// noticed it only in operation. Above all, though, the lock in between
        /// was missing - and the logger wrote past it anyway.
        ///
        /// Before connecting there is no shared output yet; then there is no input
        /// line to save either, and the scope does nothing.
        /// </remarks>
        private static ConsoleOutput.Scope Output()
            => _output is ConsoleOutput output
                   ? output.Begin()
                   : default;

        private static string BuildPrompt()
            => _question is string question
                   ? question
             : _client?.CurrentChatPartner != null
                   ? $"[{GetShortJid(_client.CurrentChatPartner!.Value)}] > "
                   : "> ";

        /// <summary>
        /// Writes something that comes unasked and restores the input line. Before
        /// <see cref="_output"/> - that is, before connecting - there is no prompt
        /// yet that would need saving.
        /// </summary>
        private static void Report(Action<TextWriter> output)
        {

            if (_output is not null)
                _output.Write(output);

            else
                output(Console.Out);

        }

        private static void WritePrompt() => _output?.WritePrompt();

        /// <summary>
        /// The account without the device, for a line on screen.
        /// </summary>
        /// <remarks>
        /// This used to cut the string at the first slash by hand. The address
        /// knows where its own resourcepart ends, so it says so.
        ///
        /// <b>Not in a room.</b> There the resourcepart is no device but the person,
        /// and the bare address is the room they are all in.
        /// </remarks>
        private static string GetShortJid(JID jid)
            => jid.Resourcepart is not null && _client?.Room(jid.Bare) is not null
                   ? DisplayText.Line(jid.ToString())
                   : jid.Bare.ToString();

        /// <summary>
        /// Who a message is from.
        /// </summary>
        /// <remarks>
        /// By what the message is and not by the rooms one is in: a last line may
        /// still arrive after leaving. The room stands before the name because one
        /// can be in several, and in two of them somebody may be called bob.
        /// </remarks>
        private static string WhoSaid(XMPPMessage message)
            => message.Type == MessageType.GroupChat || message.InARoom
                   ? DisplayText.Line(message.From.ToString())
                   : GetShortJid(message.From);

        #endregion

        #region Help texts

    private static void PrintHeader()
    {
        Console.ForegroundColor = ConsoleColor.Cyan;
        Console.WriteLine(@"
  ╔═══════════════════════════════════════════╗
      ║           XMPPConsole (.NET 11)           ║
      ║   WebSocket (RFC 7395) + Auto-Reconnect   ║
      ╚═══════════════════════════════════════════╝
    ");
            Console.ResetColor();
        }

    private static void PrintHelp()
    {
        Console.WriteLine(@"
Messages:
  /to <jid>          set the chat partner (then just type)
  /to                reset the chat partner
  /msg <jid> <text>  send a single message
  /fix <text>        correct the last message (XEP-0308)
  /re <text>         answer the last message received (XEP-0461)
  /join <room> [nick]  enter a room, /part leaves it (XEP-0045)
  /rooms             the rooms and who is in them
  /roomencrypt       make this room one that can be written in encrypted
                     (XEP-0384 in a room needs real addresses, so this makes
                      the room non-anonymous - for everybody in it)
  /unsay             take back the last thing said here (XEP-0424) - a request
                     and not a deletion: the far side decides what to do with
                     it, and the archive keeps its own copy
  /pm <nick> <text>  say something to one occupant and to nobody else in the
                     room (XEP-0045, 7.5) - it goes through the room, so a
                     nickname is all that is needed and all that is usually had
  /askvoice          ask a moderated room to be allowed to speak (XEP-0045, 8.6);
                     nobody answers it - a moderator gives the role or does not
  /grantvoice <nick> / /denyvoice <nick>
                     answer a request that arrived here
  /holdnick [name]   claim a nickname in this room so nobody else may enter
                     under it (XEP-0045, 7.10); without a name, says what is held
  /affiliations [members|admins|owners|banned]
                     who is on one of this room's lists (XEP-0045, 9.5) -
                     an affiliation outlives a visit, a role does not
  /destroyroom [elsewhere@service] [reason]
                     take this room down for everybody, for good. The address
                     is where they are sent instead, and it is the only part
                     of it that is any use to them
  /nick <name>       a different name in this room
  /topic [text]      the subject of this room
  /history [count]   what was said before, out of the archive (XEP-0313)
  /send [-e] <path>  send a file; -e encrypts it first (XEP-0363, XEP-0454),
                     and with OMEMO on the message that carries its key too
  /avatar <path>     publish a picture; /avatar off takes it down;
                     /avatar <jid> fetches somebody else's (XEP-0084)
  /invite <jid> [reason]   ask somebody into this room
  /decline <room> [reason] say no to an invitation that arrived
  /kick <nick> [reason]    throw somebody out for this visit
  /ban <nick> [reason]     keep somebody out for good
  /voice <nick> on|off     the voice in a moderated room
  /status [show] [text]  change the status (available/away/chat/dnd/xa)

Contacts (roster):
  /roster [filter]   show all contacts
  /online            only the online contacts
  /add <jid> [name] [g1,g2]  add a contact
  /remove <jid>      remove a contact
  /info <jid>        show the contact details
  /groups            groups with the number of contacts
  /pending           pending contact requests
  /accept [jid]      accept a contact request
  /deny [jid]        deny a contact request

Chat state (XEP-0085):
  /typing    send 'is typing...'
  /paused    'has stopped typing'
  /gone      leave the chat

Chat markers (XEP-0333):
  /mark received [id]   mark as received
  /mark displayed [id]  mark as read
  /mark ack [id]        acknowledge a message

Service discovery (XEP-0030):
  /disco server      query the server features
  /disco info <jid>  query the features of a JID
  /disco items <jid> list the services
  /features          show the server and our own features

PubSub (XEP-0060):
  /pubsub sub <node>              subscribe to a node
  /pubsub unsub <node>            end a subscription
  /pubsub pub <node> <id> <data>  publish an item
  /pubsub get <node> [max]        fetch items
  /pubsub create|delete <node>    create/delete a node
  /pubsub …                       the other twenty, /pubsub for the help

Connection:
  /ping [jid]     send a ping (XEP-0199)
  /sm [on|off]    stream management (XEP-0198, experimental)
  /csi [active|inactive]  client state indication (XEP-0352)
  /omemo …        end-to-end encryption (XEP-0384), /omemo for the help. Once it
                  is on, lines go encrypted to whoever has it
  /keepalive [s]  show or set the keepalive interval
  /who            show the status
  /carbons        message carbons status
  /raw            toggle the XML debug display
  /reconnect      connect again
  /disconnect     disconnect
  /quit           quit

Features:
  ✓ SCRAM-SHA-1/256 + SASL PLAIN authentication
  ✓ WebSocket transport (RFC 7395)
  ✓ Auto-reconnect with exponential backoff
  ✓ Keepalive (prevents the server timeout)
  ✓ Service Discovery (XEP-0030)
  ✓ Entity Capabilities (XEP-0115)
  ✓ Ping (XEP-0199)
      ✓ Chat Markers (XEP-0333)
      ✓ Receipts (XEP-0184) with spoofing protection
      ✓ Carbons (XEP-0280) with spoofing protection
    ");
        }

    private static void PrintUsage()
    {
        Console.WriteLine(@"
Usage: XMPPConsole [options]

Options:
  -j, --jid <jid>         JID (e.g. user@jabber.org)
  -p, --password <pw>     password
  -w, --websocket <uri>   WebSocket URI (e.g. wss://jabber.org:5443/ws).
                          wss:// only - over ws:// the login travels readable
                          and a man in the middle can talk the handshake down
                          to SASL PLAIN, which is the password itself.
      --insecure          allow a ws:// endpoint anyway, for a server on the
                          same machine or a test setup without a certificate
      --sasl <mechanism>  the weakest SASL mechanism still accepted; default
                          SCRAM-SHA-256. Lower it only for a server that
                          cannot: --sasl SCRAM-SHA-1, or --sasl PLAIN, which
                          demands nothing.
      --trust-announcement
                          carry on when the server signs a different mechanism
                          list than the one that arrived (XEP-0474). That is
                          either a man in the middle or a server on a later
                          revision of an experimental XEP, and nothing here
                          tells the two apart - so this is for whoever has
                          established which. The login is still not counted as
                          verified and every one is logged as a warning.
      --keep-reconnecting
                          a connection that is lost is tried for until it is
                          back, at most half a minute apart, and not only five
                          times. For a console that is left running by itself.
                          The first connection keeps its five attempts, and so
                          does /reconnect.
  -v, --verbose           verbose logging (trace level)
      --chatlogs <dir>    keep the conversations as text under
                          <dir>/<jid>/<jid>_yyyyMM.log, presence included
      --storeChatMedia    fetch shared files into <dir>/<jid>/media/, named
                          after the moment they arrived. Needs --chatlogs.
                          Only aesgcm:// links and messages that are nothing
                          but one https:// URL - that is how a file is handed
                          over; a link inside a sentence is not.
  -h, --help              show this help

Exit code: 0 after a session that was ended, 1 when there never was one.

    Examples:
      XMPPConsole -j user@jabber.org -p secret
      XMPPConsole -j user@example.com -p pw -w wss://xmpp.example.com/ws
    ");
        }

        #endregion

    }

}
