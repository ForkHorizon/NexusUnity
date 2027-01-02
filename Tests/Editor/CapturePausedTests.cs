// EditMode tests: a capture needs no player frame, and a picture of a paused game is current or carries the mark.
using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityMCP.Editor.Capture;
using UnityMCP.Editor.Commands;

namespace UnityMCP.Editor.Tests
{
    public class CapturePausedTests
    {
        private static readonly byte[] PngSignature = { 137, 80, 78, 71 };

        // Not a [UnityTest]: a yield would let Unity run frames, and frames complete the request without the poll.
        [Test]
        public void Poll_AdvancesTheRequestItself()
        {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
            {
                Assert.Ignore("A GPU readback needs a graphics device.");
            }

            DriverOwnedReadback.ResetReloadingForTests();
            try
            {
                RenderTexture texture = RenderTexture.GetTemporary(16, 16, 0, GraphicsFormat.R8G8B8A8_UNorm);
                Assert.IsTrue(texture.Create(), "A texture that is not created yet fails the request at once.");
                Task<byte[]> read = DriverOwnedReadback.ReadAndEncode(
                    texture, new Vector2Int(16, 16), new CaptureRequest(), new CaptureTimings(), CancellationToken.None);
                GL.Flush();
                PollUntilCompleted(read, TimeSpan.FromSeconds(5));

                Assert.IsTrue(read.IsCompleted, "Without a player frame the readback never completed.");
                Assert.IsNull(read.Exception);
                CollectionAssert.AreEqual(PngSignature, read.Result.Take(PngSignature.Length));
            }
            finally
            {
                if (DriverOwnedReadback.PendingCount != 0) DriverOwnedReadback.NotifyDomainReloadForTests();
                DriverOwnedReadback.ResetReloadingForTests();
            }
        }

        [Test]
        public void Paused_WithoutCameraRoute_IsMarked()
        {
            Assert.IsTrue(GameViewCaptureSource.MayBeStale(true, true, false, true));
            Assert.IsTrue(GameViewCaptureSource.MayBeStale(true, false, false, true));
        }

        [Test]
        public void Paused_WithCameraRoute_IsNotMarked()
        {
            Assert.IsFalse(GameViewCaptureSource.MayBeStale(true, false, true, true));
        }

        [Test]
        public void PauseButtonInEditMode_ChangesNothing([Values] bool editorActive, [Values] bool cameraRouteUsed)
        {
            Assert.AreEqual(
                GameViewCaptureSource.MayBeStale(false, editorActive, cameraRouteUsed),
                GameViewCaptureSource.MayBeStale(false, editorActive, cameraRouteUsed, true));
        }

        [Test]
        public void Result_NamesThePauseOnlyWhilePaused()
        {
            Assert.IsTrue(JObject.FromObject(new NexusCaptureResult { IsPaused = true }).Value<bool?>("is_paused") ?? false);
            Assert.IsFalse(JObject.FromObject(new NexusCaptureResult { IsPlaying = true }).ContainsKey("is_paused"));
        }

        [Test]
        public void Command_PassesThePauseOn()
        {
            Assert.IsTrue(CapturedData(isPaused: true).Value<bool?>("is_paused") ?? false);
            Assert.IsFalse(CapturedData(isPaused: false).ContainsKey("is_paused"));
        }

        private static JObject CapturedData(bool isPaused)
        {
            Func<CaptureRequest, CancellationToken, Task<CaptureResult>> previous = CaptureGameViewCommand.Capture;
            try
            {
                CaptureGameViewCommand.Capture = (request, token) =>
                    Task.FromResult(new CaptureResult { CompressedBytes = new byte[] { 1 }, IsPaused = isPaused });
                JToken answer = new CaptureGameViewCommand()
                    .ExecuteAsync(new JObject(), CancellationToken.None).GetAwaiter().GetResult();
                return (JObject)answer["data"];
            }
            finally
            {
                CaptureGameViewCommand.Capture = previous;
            }
        }

        private static void PollUntilCompleted(Task read, TimeSpan limit)
        {
            var watch = Stopwatch.StartNew();
            while (!read.IsCompleted && watch.Elapsed < limit)
            {
                DriverOwnedReadback.PollPendingForTests();
                if (!read.IsCompleted) Thread.Sleep(5);
            }
        }
    }
}
