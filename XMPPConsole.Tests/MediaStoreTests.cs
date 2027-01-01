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
using System.Net;

using NUnit.Framework;

using org.GraphDefined.Vanaheimr.XMPPConsole.ChatLogs;

#endregion

namespace org.GraphDefined.Vanaheimr.XMPPConsole.Tests
{

    /// <summary>
    /// How long a stranger's file may keep a download open.
    /// </summary>
    [TestFixture]
    public class MediaStoreTests
    {

        #region Data, SetUp / TearDown

        private String directory = null!;

        // A documentation address (RFC 5737): public to the check, and never
        // reached, because the handler below answers instead.
        private static readonly Uri File = new ("https://203.0.113.7/photo.jpg");

        [SetUp]
        public void Prepare()
            => directory = Directory.CreateTempSubdirectory("xmppconsole-media-").FullName;

        [TearDown]
        public void CleanUp()
            => Directory.Delete(directory, recursive: true);

        /// <summary>
        /// Answers with the headers at once and with this as the body.
        /// </summary>
        private sealed class Answer(Stream Body) : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage  request,
                                                                   CancellationToken   cancellationToken)
                => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(Body) });
        }

        /// <summary>
        /// One byte every few milliseconds, for as long as anybody reads.
        /// </summary>
        private sealed class Dripping : Stream
        {

            public override async ValueTask<Int32> ReadAsync(Memory<Byte> buffer, CancellationToken cancellationToken = default)
            {
                await Task.Delay(20, cancellationToken);
                buffer.Span[0] = 0;
                return 1;
            }

            public override Int32    Read(Byte[] buffer, Int32 offset, Int32 count) => throw new NotSupportedException();
            public override Boolean  CanRead   => true;
            public override Boolean  CanSeek   => false;
            public override Boolean  CanWrite  => false;
            public override Int64    Length    => throw new NotSupportedException();
            public override Int64    Position  { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
            public override void     Flush()   { }
            public override Int64    Seek(Int64 offset, SeekOrigin origin)           => throw new NotSupportedException();
            public override void     SetLength(Int64 value)                          => throw new NotSupportedException();
            public override void     Write(Byte[] buffer, Int32 offset, Int32 count) => throw new NotSupportedException();

        }

        #endregion


        #region ADrippingBody_EndsWithTheClock()

        /// <summary>
        /// The headers are there at once, the body never ends.
        /// </summary>
        /// <remarks>
        /// <c>HttpClient.Timeout</c> is over as soon as the headers have been
        /// read, when the body is read as a stream - so the five minutes this
        /// class promised were a promise about the first few hundred bytes.
        /// </remarks>
        [Test, CancelAfter(20000)]
        public async Task ADrippingBody_EndsWithTheClock(CancellationToken CancellationToken)
        {

            var store    = new MediaStore(directory, new Answer(new Dripping()), TimeSpan.FromSeconds(1));
            var watch    = Stopwatch.StartNew();
            var outcome  = await store.FetchAsync("eve@example.org", File, DateTime.Now, CancellationToken);

            Assert.Multiple(() =>
            {
                Assert.That(outcome,            Is.EqualTo("not fetched: not finished within 1 seconds"));
                Assert.That(watch.Elapsed,      Is.LessThan(TimeSpan.FromSeconds(10)));
                Assert.That(Directory.GetFileSystemEntries(directory), Is.Empty);
            });

        }

        #endregion

        #region AnOrdinaryFile_IsStored()

        [Test]
        public async Task AnOrdinaryFile_IsStored()
        {

            var store    = new MediaStore(directory, new Answer(new MemoryStream([1, 2, 3])), TimeSpan.FromSeconds(10));
            var outcome  = await store.FetchAsync("bob@example.org", File, new DateTime(2026, 12, 27, 13, 0, 0));

            Assert.Multiple(() =>
            {
                Assert.That(outcome, Is.EqualTo("stored: media/20261227_130000_photo.jpg  (3 bytes)"));
                Assert.That(System.IO.File.ReadAllBytes(Path.Combine(directory, "bob@example.org", "media",
                                                                     "20261227_130000_photo.jpg")),
                            Is.EqualTo(new Byte[] { 1, 2, 3 }));
            });

        }

        #endregion

    }

}
