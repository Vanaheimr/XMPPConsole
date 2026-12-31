# Working on XMPPConsole

XMPPConsole is the interactive XMPP client of the Vanaheimr family: a prompt, a
`/command` for everything, and a log of what was said. It is user interface and
nothing else — the protocol lives in Ratatoskr, a submodule under `libs/`. Use
English for code, comments, documentation and commit messages; German with the
maintainer unless asked otherwise.

## Find the right file

The program is in `XMPPConsole/`, its tests in `XMPPConsole.Tests/`.

| Area | Files in `XMPPConsole/` |
| --- | --- |
| Command line, command dispatch, everything shown | `Program.cs` |
| Which endpoints are opened at all | `EndpointPolicy.cs` |
| What is said about a lost connection, on screen and in the log | `ConnectionNotes.cs` |
| Rooms to go back into, and rooms we were put out of | `RoomsToReturnTo.cs` |
| Whether being out of a room means thrown out, and what it is called | `RoomDeparture.cs` |
| Our own encrypted lines, back from a room | `EncryptedRoomLines.cs` |
| Whether a line to one person goes encrypted, in the clear, or not at all | `LinesToOnePerson.cs` |
| Where the OMEMO identity is kept, and by whom | `OmemoStorePath.cs` |
| The chat log, its paths, its notes in brackets, and shared files | `ChatLogs/` |
| The one door to the screen, and the line being typed | `ConsoleUI/` |

[README.md](README.md) describes every command and option.
[docs/STANDARDS.md](docs/STANDARDS.md) is the target scope and not the status.

## Rules to keep

- **`libs/` is not edited here.** Ratatoskr, Hermod, Styx, MetrologicalCBOR.NET
  and TOTP.NET are pinned submodules. A mistake in one of them is corrected in
  its own repository, with a test there, and arrives here as a new pin. Commit
  the pin only once that revision is on GitHub, or no clone can fetch it.
- **`Program.cs` holds no protocol logic.** What can be decided without the
  screen gets a class of its own, which can then be tested without one.
- **Both references to Ratatoskr stay**, in `XMPPConsole.csproj`. One is always
  off; without the second XMPPConformanceTests stops building.
- **Everything shown goes through `ConsoleOutput`.** An event handler takes
  `using var scope = Output();` first. A bare `Console.WriteLine` from an event
  lands in the middle of what somebody is typing.
- **A stranger's text is shown through `DisplayText`**, and becomes a file name
  only through `ChatLogPaths`. Nicknames, reasons, subjects and ids all come
  from strangers.
- **Never say "sent" for what was not.** Most mistakes found here were a line
  that went nowhere, or in the clear, and was reported and logged as said.
- **A room and one occupant of it are two addressees.** `room@service` is
  everybody, `room@service/nick` is one of them. Keep them apart wherever
  something is sent, corrected, taken back or logged.
- `ws://` is refused unless `--insecure` says otherwise.
- **An existing OMEMO store is never overwritten**, and never shared by two
  running consoles. For a trial run set `XMPPCONSOLE_DATA` to a directory of
  its own.
- JIDs, passwords, OMEMO stores and chat logs do not go into the repository.
  `.gitignore` says which files those are, and why.

## Build and test

You need the .NET 11 SDK. The submodules are the rest of the build.

```sh
git submodule update --init
dotnet build XMPPConsole.Tests/XMPPConsole.Tests.csproj --configuration Release
dotnet test XMPPConsole.Tests/XMPPConsole.Tests.csproj --configuration Release --no-build
```

- Nothing is skipped, on either platform. Read a skipped test as a question.
- Run some of them with `--filter "Name~ThrownOut"`.
- If only this repository changed, `-p:BuildProjectReferences=false` leaves the
  libraries as they were last built in that configuration, which is most of the
  time a build takes.
- `ConsoleSessionTests` starts the program as a process, against the
  `XMPPServer` of Ratatoskr, types into it and reads what it shows. That server
  has no room service, so a room is played by the test, and no HTTPS. A change
  to rooms is not proven against a real service until it ran against one.
- `TypeAsync(line, until)` looks only at what is shown after the line.
  `ShowsAsync(text)` looks from the beginning and is content with an old one.
- On a busy machine a test that waits may run out of time. Run it again alone
  before calling it broken, and say so when you did.
- CI runs on windows-latest and in a `debian:13` container against the pins; the
  nightly runs the same against the master of every submodule. Red on exactly
  one platform is the signal worth having: a file name means something else on
  each of them.

## Style

Follow the code around you: framework type names (`String`, `Int32`,
`Boolean`), aligned columns, `#region` blocks, XML documentation, parameters in
PascalCase. Comments say why, and what went wrong before. New files start with
the Apache 2.0 header of the existing ones. Tests are NUnit with `Assert.That`
and a `#region` per test, named after what must hold.

Sources and Markdown are CRLF in a Windows working tree, and LF in the index.
`sed -i` in Git Bash turns them into LF; look at `git ls-files --eol -m` before
you commit.

## Prepare the change

- Add a test that fails without the change, and see it fail.
- Run the whole suite, on Windows and on Debian 13 if you can. State which
  checks you ran and which you left out.
- The number of tests stands in three places: at the top of
  [README.md](README.md), in `ci.yml` and in `nightly.yml`.
- Describe a new command or option in [README.md](README.md) and in the help of
  the program.
- Commit and push only when asked to. The first line of a commit message is a
  sentence saying what is different for whoever uses the program.
- Commits are GPG-signed. Never bypass signing; if the key is locked, ask.
- Push to all three remotes, and check each one afterwards rather than the last
  command's output:
  1. `origin` — `git@github.com:Vanaheimr/XMPPConsole.git`
  2. `git1` — `ssh://git@git1.graphdefined.com:5001/Vanaheimr/XMPPConsole.git`
  3. `git2` — `ssh://git@git2.graphdefined.com:5002/Vanaheimr/XMPPConsole.git`
- Vulnerabilities are reported privately. See [SECURITY.md](SECURITY.md).
