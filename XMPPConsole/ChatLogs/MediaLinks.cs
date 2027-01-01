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

using System.Text.RegularExpressions;

using org.GraphDefined.Vanaheimr.Ratatoskr;

#endregion

namespace org.GraphDefined.Vanaheimr.XMPPConsole.ChatLogs
{

    /// <summary>
    /// Which links in a message body are a shared file, and which are merely a
    /// link.
    /// </summary>
    /// <remarks>
    /// XMPP has an element for this - <c>&lt;x xmlns='jabber:x:oob'&gt;</c>,
    /// XEP-0066 - and since D119 Ratatoskr reads it:
    /// <c>XMPPMessage.FileUrl</c> says outright what a message is about, and
    /// where it speaks it is believed over anything here.
    ///
    /// <b>This stays for the messages that carry no such element</b>, which is
    /// most of what is in the wild: a client that sends an <c>aesgcm://</c> URL
    /// in a bare body is doing the ordinary thing, and the body is then all
    /// there is. Two rules for that case, and the reason for each:
    ///
    /// <b>aesgcm:// always.</b> That scheme exists for nothing but a shared
    /// file (XEP-0454): the URL carries the key to decrypt it. Nobody writes
    /// one in passing.
    ///
    /// <b>https:// only when the body is the URL and nothing else.</b> That is
    /// how a client sends an upload per XEP-0363 - the body repeats the URL
    /// precisely because the receiver may not read the OOB element. A link
    /// inside a sentence is a different act: somebody is pointing at something,
    /// not handing it over. Fetching those would turn every news article
    /// anybody mentions into a download, and would let whoever may write to us
    /// decide what our machine fetches.
    /// </remarks>
    public static class MediaLinks
    {

        /// <summary>
        /// Recognises a URL of one of the two schemes. Deliberately not a
        /// general URL pattern: what is not http, https or aesgcm is not
        /// fetched anyway.
        /// </summary>
        private static readonly Regex urlPattern =
            new(@"\b(?:aesgcm|https?)://[^\s<>""]+",
                RegexOptions.Compiled | RegexOptions.IgnoreCase);


        #region Detect(Body)

        /// <summary>
        /// The links from this body that are to be fetched - in the order they
        /// appear, without repetition.
        /// </summary>
        public static IReadOnlyList<Uri> Detect(String? Body)
        {

            var found = new List<Uri>();

            if (Body is null)
                return found;

            var trimmed = Body.Trim();

            if (trimmed.Length == 0)
                return found;

            var matches = urlPattern.Matches(trimmed);

            // The whole body is one URL and nothing else: a handed-over file,
            // whichever scheme it uses.
            var bodyIsNothingButOneUrl = matches.Count == 1 &&
                                         matches[0].Length == trimmed.Length;

            foreach (Match match in matches)
            {

                var text = TrimTrailingPunctuation(match.Value);

                if (!Uri.TryCreate(text, UriKind.Absolute, out var uri))
                    continue;

                var isEncryptedUpload = AesGcmUrl.IsAesGcmUrl(uri);

                if (!isEncryptedUpload && !bodyIsNothingButOneUrl)
                    continue;

                // Plain http is not fetched. The file would travel readable,
                // and a shared file is nothing this side wants to make more
                // public than the sender did.
                if (!isEncryptedUpload &&
                    !uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase))
                    continue;

                if (!found.Any(known => known.AbsoluteUri == uri.AbsoluteUri))
                    found.Add(uri);

            }

            return found;

        }

        #endregion

        #region WithoutKeys(Text)

        /// <summary>
        /// An address that carries a key, wherever it stands in a text.
        /// </summary>
        private static readonly Regex encryptedFilePattern =
            new(@"aesgcm://([^\s<>""#]*)#[^\s<>""]*",
                RegexOptions.Compiled | RegexOptions.IgnoreCase);

        /// <summary>
        /// The text as it may be written down: the address of an encrypted file
        /// without its key.
        /// </summary>
        /// <remarks>
        /// An aesgcm address carries the key to the file in its fragment
        /// (XEP-0454). A log travels further than the file: it is quoted, pasted
        /// into a bug report, sent on.
        ///
        /// By the text and not by whether the address can be read: a key behind an
        /// address with a mistake in it is a key all the same.
        /// </remarks>
        public static String WithoutKeys(String Text)

            => encryptedFilePattern.Replace(Text, "https://$1 (aesgcm, key not recorded)");

        #endregion

        #region TrimTrailingPunctuation(Text)

        /// <summary>
        /// Drops the punctuation a sentence leaves clinging to its last URL.
        /// </summary>
        /// <remarks>
        /// "look at https://example.org/a.jpg." ends in a full stop that is not
        /// part of the address. A closing bracket only counts as punctuation
        /// when no opening one precedes it in the URL, because
        /// "https://example.org/a_(b).jpg" is a perfectly ordinary address.
        /// </remarks>
        internal static String TrimTrailingPunctuation(String Text)
        {

            var end = Text.Length;

            while (end > 0)
            {

                var last = Text[end - 1];

                if (last is '.' or ',' or ';' or ':' or '!' or '?' or '"' or '\'')
                    end--;

                else if (last == ')' && Text[..(end - 1)].Count(c => c == '(') <
                                        Text[..end].Count(c => c == ')'))
                    end--;

                else
                    break;

            }

            return Text[..end];

        }

        #endregion

    }

}
