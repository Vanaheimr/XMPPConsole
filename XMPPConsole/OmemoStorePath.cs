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
    /// Where the OMEMO identity of an account is kept.
    /// </summary>
    /// <remarks>
    /// <b>Not beside the program.</b> That is where it lay, and beside the
    /// program means in the directory the compiler writes to: Debug and Release
    /// were two devices, the step from .NET 10 to .NET 11 was a third, and
    /// cleaning the build threw the identity away together with every
    /// fingerprint anybody had compared. To the contacts each of those looks
    /// exactly like somebody pushing in between.
    ///
    /// It belongs to the person and not to the build, so it lies where the
    /// system keeps such things: <c>%LOCALAPPDATA%\XMPPConsole</c> on Windows,
    /// <c>~/.local/share/XMPPConsole</c> on Linux.
    /// </remarks>
    public static class OmemoStorePath
    {

        /// <summary>
        /// The environment variable that names another directory - for a second
        /// identity, a portable installation, or a test.
        /// </summary>
        public const String DirectoryVariable = "XMPPCONSOLE_DATA";


        #region DataDirectory()

        /// <summary>
        /// The directory the identities are kept in.
        /// </summary>
        public static String DataDirectory()
        {

            if (Environment.GetEnvironmentVariable(DirectoryVariable) is { Length: > 0 } named)
                return Path.GetFullPath(named);

            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData,
                                                  Environment.SpecialFolderOption.DoNotVerify);

            // A service account without a home directory has no such place.
            return local.Length == 0
                       ? AppContext.BaseDirectory
                       : Path.Combine(local, "XMPPConsole");

        }

        #endregion

        #region FileNameFor(BareJID)

        /// <summary>
        /// The JID is in the name: two accounts on the same machine are two
        /// devices and must not share a fingerprint.
        /// </summary>
        public static String FileNameFor(String BareJID)
            => $"omemo-{BareJID.Replace('@', '_')}.json";

        #endregion

        #region Exists(BareJID, DataDirectory, FormerDirectory)

        /// <summary>
        /// Whether this account has an identity already, here or at the former
        /// place. Asking leaves nothing behind.
        /// </summary>
        public static Boolean Exists(String  BareJID,
                                     String  DataDirectory,
                                     String  FormerDirectory)

            => File.Exists(Path.Combine(DataDirectory,   FileNameFor(BareJID))) ||
               File.Exists(Path.Combine(FormerDirectory, FileNameFor(BareJID)));

        #endregion

        #region Claim(File)

        /// <summary>
        /// Takes a store for this program alone, until what is returned is
        /// disposed of or the program ends.
        /// </summary>
        /// <returns>Null when another console has it.</returns>
        /// <remarks>
        /// Two programs on one store are one device with two ratchets: each
        /// writes the whole file as it knows it, and what the other has done
        /// since is gone.
        ///
        /// On a file beside it, because the store itself is replaced with every
        /// change. That file stays behind and is empty.
        /// </remarks>
        public static IDisposable? Claim(String File)
        {
            try
            {
                return new FileStream(File + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException)
            {
                return null;
            }
        }

        #endregion

        #region Prepare(BareJID, DataDirectory, FormerDirectory, out MovedFrom)

        /// <summary>
        /// The file for this account, with its directory in place - and with a
        /// store from the former place brought along.
        /// </summary>
        /// <param name="FormerDirectory">
        /// Where the store lay before: beside the program.
        /// </param>
        /// <param name="MovedFrom">
        /// Where it was taken from, or null when there was nothing to take. A
        /// store already at the new place is never overwritten.
        /// </param>
        /// <remarks>
        /// <b>Moved and not copied.</b> Two copies are one device with two
        /// ratchets: whichever is used second decrypts nothing any more, and
        /// the one forgotten is a secret key lying about in a build directory.
        /// </remarks>
        public static String Prepare(String       BareJID,
                                     String       DataDirectory,
                                     String       FormerDirectory,
                                     out String?  MovedFrom)
        {

            MovedFrom = null;

            // On Unix only for the owner, like the file itself. On Windows the
            // profile it lies in already is.
            if (OperatingSystem.IsWindows())
                Directory.CreateDirectory(DataDirectory);
            else
                Directory.CreateDirectory(DataDirectory,
                                          UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

            var file    = Path.Combine(DataDirectory,   FileNameFor(BareJID));
            var former  = Path.Combine(FormerDirectory, FileNameFor(BareJID));

            if (!File.Exists(file) && File.Exists(former))
            {
                File.Move(former, file);
                MovedFrom = former;
            }

            return file;

        }

        #endregion

    }

}
