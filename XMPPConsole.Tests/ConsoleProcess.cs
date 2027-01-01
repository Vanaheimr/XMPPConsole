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

using System.Diagnostics;
using System.Text;

using org.GraphDefined.Vanaheimr.Ratatoskr;
using org.GraphDefined.Vanaheimr.Ratatoskr.Server;

#endregion

namespace org.GraphDefined.Vanaheimr.XMPPConsole.Tests
{

    /// <summary>
    /// The console as whoever uses it has it: a program of its own, with
    /// something typed in at one end and something to read at the other - and
    /// the server that comes with Ratatoskr on the far side.
    /// </summary>
    /// <remarks>
    /// Everything it keeps lies in a directory made for it and thrown away
    /// afterwards, the OMEMO identity included.
    /// </remarks>
    internal sealed class ConsoleProcess : IAsyncDisposable
    {

        #region Data / Properties

        private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

        private readonly StringBuilder  shown    = new();
        private readonly Process        process;
        private readonly String         directory;
        private readonly Boolean        ownsDirectory;

        /// <summary>
        /// Everything written so far, on either of the two streams.
        /// </summary>
        public String Shown
        {
            get { lock (shown) return shown.ToString(); }
        }

        /// <summary>
        /// Where the conversations are written to.
        /// </summary>
        public String ChatLogs
            => Path.Combine(directory, "chatlogs");

        /// <summary>
        /// Where the OMEMO identities are kept.
        /// </summary>
        public String Data
            => Path.Combine(directory, "data");

        #endregion

        #region Start(Arguments)

        private ConsoleProcess(IEnumerable<String> Arguments, ConsoleProcess? Beside = null)
        {

            ownsDirectory  = Beside is null;
            directory      = Beside?.directory ?? Directory.CreateTempSubdirectory("xmppconsole-").FullName;

            var start = new ProcessStartInfo("dotnet") {
                            RedirectStandardInput   = true,
                            RedirectStandardOutput  = true,
                            RedirectStandardError   = true,
                            StandardInputEncoding   = new UTF8Encoding(false),
                            StandardOutputEncoding  = Encoding.UTF8,
                            CreateNoWindow          = true
                        };

            start.Environment[OmemoStorePath.DirectoryVariable] = Data;

            start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "XMPPConsole.dll"));

            foreach (var argument in Arguments)
                start.ArgumentList.Add(argument);

            start.ArgumentList.Add("--chatlogs");
            start.ArgumentList.Add(ChatLogs);

            process = Process.Start(start)!;

            _ = PumpAsync(process.StandardOutput);
            _ = PumpAsync(process.StandardError);

        }

        public static ConsoleProcess Start(params String[] Arguments)
            => new (Arguments);

        /// <summary>
        /// Starts it for this account.
        /// </summary>
        /// <param name="Beside">
        /// One started before, whose directory this one works in as well - and
        /// which has to be disposed of after it.
        /// </param>
        /// <param name="Options">Further options of the command line.</param>
        public static ConsoleProcess StartFor(XMPPServer Server, String Account, ConsoleProcess? Beside = null, params String[] Options)

            => new (["-j", $"{Account}@{Server.Domain}",
                     "-p", "pw",
                     "-w", Server.Uri.ToString(),
                     "--insecure",
                     .. Options],
                    Beside);

        /// <summary>
        /// Starts it for this account and waits until it takes commands.
        /// </summary>
        public static async Task<ConsoleProcess> LoggedInAsync(XMPPServer Server, String Account, ConsoleProcess? Beside = null, params String[] Options)
        {

            var console = StartFor(Server, Account, Beside, Options);

            await console.ShowsAsync("Carbons (XEP-0280) with spoofing protection");

            return console;

        }

        private async Task PumpAsync(StreamReader Reader)
        {

            var buffer = new Char[4096];

            while (await Reader.ReadAsync(buffer) is > 0 and var read)
                lock (shown)
                {

                    // A program that writes without an end is a finding, and
                    // not a reason for the test runner to run out of memory.
                    if (shown.Length < 1_000_000)
                        shown.Append(buffer, 0, read);

                }

        }

        #endregion


        #region TypeAsync(Line) / EndInput()

        public async Task TypeAsync(String Line)
        {
            await process.StandardInput.WriteLineAsync(Line);
            await process.StandardInput.FlushAsync();
        }

        /// <summary>
        /// Types a line and waits for what it leads to.
        /// </summary>
        public async Task TypeAsync(String Line, String Until)
        {
            var before = Shown.Length;
            await TypeAsync(Line);
            await ShowsAsync(Until, before);
        }

        public void EndInput()
            => process.StandardInput.Close();

        #endregion

        #region ShowsAsync(Text) / ExitsAsync() / LogOf(JID)

        /// <summary>
        /// Waits until this has been written.
        /// </summary>
        /// <param name="From">Where to begin looking.</param>
        /// <param name="Within">How long it may take, where that is longer than usual.</param>
        public async Task ShowsAsync(String Text, Int32 From = 0, TimeSpan? Within = null)
        {

            var watch = Stopwatch.StartNew();

            while (Shown.IndexOf(Text, From, StringComparison.Ordinal) < 0)
            {

                if (watch.Elapsed > (Within ?? Patience) || process.HasExited)
                {

                    // What came with the last breath is still on its way.
                    await Task.Delay(300);

                    if (Shown.IndexOf(Text, From, StringComparison.Ordinal) >= 0)
                        return;

                    throw new TimeoutException($"'{Text}' was never shown" +
                                               (process.HasExited ? " - the program has ended" : "") +
                                               $". What was:\n{Shown[From..]}");

                }

                await Task.Delay(20);

            }

        }

        /// <summary>
        /// Waits for the end of the program.
        /// </summary>
        /// <returns>The exit code.</returns>
        public async Task<Int32> ExitsAsync()
        {

            using var patience = new CancellationTokenSource(Patience);

            await process.WaitForExitAsync(patience.Token);
            await Task.Delay(100);

            return process.ExitCode;

        }

        /// <summary>
        /// The lines of the chat log of this conversation, without its header.
        /// </summary>
        public String[] LogOf(String JID)
            => Directory.Exists(Path.Combine(ChatLogs, JID))
                   ? [.. Directory.GetFiles(Path.Combine(ChatLogs, JID), "*.log").
                                   SelectMany(File.ReadAllLines).
                                   Where     (line => !line.StartsWith('#'))]
                   : [];

        #endregion

        #region DisposeAsync()

        public async ValueTask DisposeAsync()
        {

            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync();
            }

            process.Dispose();

            if (ownsDirectory)
                await DeleteDirectoryAsync();

        }

        /// <summary>
        /// Throws the directory away, and waits a moment where it is still in
        /// use.
        /// </summary>
        /// <remarks>
        /// On Windows a file can be held a little longer than the program that
        /// had it open is there, and what is held cannot be deleted. The lock
        /// file of the OMEMO keys is open until the very end. What is still
        /// held after ten seconds is held by somebody, and that is said.
        /// </remarks>
        private async Task DeleteDirectoryAsync()
        {

            var watch = Stopwatch.StartNew();

            while (true)
            {
                try
                {
                    Directory.Delete(directory, recursive: true);
                    return;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException &&
                                          watch.Elapsed < TimeSpan.FromSeconds(10))
                {
                    await Task.Delay(50);
                }
            }

        }

        #endregion

    }

}
