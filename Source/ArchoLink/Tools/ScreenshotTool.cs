using System;
using System.Text.Json.Nodes;
using ArchoLink.Mcp;
using UnityEngine;

namespace ArchoLink.Tools
{
    /// <summary>
    /// take_screenshot: captures the game window so the AI can see the colony.
    /// Always listed, but only captures while "Archotech Vision" is ticked in the mod settings.
    /// </summary>
    public static class ScreenshotTool
    {
        const int DefaultMaxWidth = 1280;
        const int JpegQuality = 80;

        public static void Register(McpServer server)
        {
            server.AddTool(new McpTool
            {
                Name = "take_screenshot",
                Description =
                    "Capture the RimWorld game window exactly as the player sees it, including the UI, and return it " +
                    "as an image. Use it to look at the map, a colonist, or an open menu. Works in a colony and at the main menu. " +
                    "The player must have enabled Archotech Vision in the ArchoLink mod settings.",
                ReadOnly = true,
                InputSchema = new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = new JsonObject
                    {
                        ["max_width"] = new JsonObject
                        {
                            ["type"] = "integer",
                            ["minimum"] = 320,
                            ["maximum"] = 3840,
                            ["description"] = $"Optional. Scale the image down to this many pixels wide, keeping the aspect ratio " +
                                              $"(never enlarged beyond the game window). Default {DefaultMaxWidth}.",
                        },
                    },
                },
                // Always listed. The Archotech Vision setting is checked on each call instead, so flipping it
                // takes effect immediately without the AI client having to reconnect.
                ContentHandler = args =>
                {
                    if (ArchoLinkMod.Settings == null || !ArchoLinkMod.Settings.archotechVision)
                        throw new McpToolException(
                            "Archotech Vision is disabled. Enable it in the ArchoLink mod settings to allow screenshots.");

                    int maxWidth = args["max_width"]?.GetValue<int>() ?? DefaultMaxWidth;
                    maxWidth = Math.Clamp(maxWidth, 320, 3840);
                    Shot shot = MainThread.Run(() => Capture(maxWidth), requireColony: false, atEndOfFrame: true);
                    return new JsonArray(
                        McpContent.Image(shot.Jpeg, "image/jpeg"),
                        McpContent.Text($"Screenshot of the RimWorld window, {shot.Width}x{shot.Height} " +
                                        $"(game window is {shot.SourceWidth}x{shot.SourceHeight})."));
                },
            });
        }

        sealed class Shot
        {
            public byte[] Jpeg;
            public int Width, Height, SourceWidth, SourceHeight;
        }

        // Runs on the main thread at the end of a frame: the screen can only be read once the frame is drawn,
        // and textures must be created on the main thread.
        static Shot Capture(int maxWidth)
        {
            Texture2D screen = ScreenCapture.CaptureScreenshotAsTexture();
            Texture2D scaled = null;
            try
            {
                int srcW = screen.width, srcH = screen.height;
                Color32[] src = screen.GetPixels32();
                if (IsBlank(src))
                    throw new McpToolException("Couldn't read the game window (the capture was blank). " +
                                               "Make sure RimWorld isn't minimized and try again.");

                // Shrink to exactly maxWidth (keeping the aspect ratio) with a box filter, so text stays
                // readable and the image stays small. Never enlarge.
                int dstW = Math.Min(srcW, maxWidth);
                int dstH = Math.Max(1, (int)Math.Round(srcH * (dstW / (double)srcW)));
                Color32[] dst = dstW == srcW ? src : Downscale(src, srcW, srcH, dstW, dstH);

                scaled = new Texture2D(dstW, dstH, TextureFormat.RGBA32, false);
                scaled.SetPixels32(dst);
                scaled.Apply();

                return new Shot
                {
                    Jpeg = scaled.EncodeToJPG(JpegQuality),
                    Width = dstW, Height = dstH, SourceWidth = srcW, SourceHeight = srcH,
                };
            }
            finally
            {
                UnityEngine.Object.Destroy(screen);
                if (scaled != null) UnityEngine.Object.Destroy(scaled);
            }
        }

        /// <summary>
        /// Box-filter downscale to any size: each output pixel is the average of the source pixels its area
        /// covers. Works for ratios that aren't whole numbers, e.g. 1920 to 1280 wide.
        /// </summary>
        static Color32[] Downscale(Color32[] src, int srcW, int srcH, int dstW, int dstH)
        {
            var dst = new Color32[dstW * dstH];
            double sx = srcW / (double)dstW, sy = srcH / (double)dstH;
            for (int y = 0; y < dstH; y++)
            {
                int y0 = (int)(y * sy), y1 = Math.Min(srcH, Math.Max(y0 + 1, (int)Math.Ceiling((y + 1) * sy)));
                for (int x = 0; x < dstW; x++)
                {
                    int x0 = (int)(x * sx), x1 = Math.Min(srcW, Math.Max(x0 + 1, (int)Math.Ceiling((x + 1) * sx)));
                    int r = 0, g = 0, b = 0;
                    for (int yy = y0; yy < y1; yy++)
                    {
                        int row = yy * srcW;
                        for (int xx = x0; xx < x1; xx++)
                        {
                            Color32 c = src[row + xx];
                            r += c.r; g += c.g; b += c.b;
                        }
                    }
                    int area = (y1 - y0) * (x1 - x0);
                    dst[y * dstW + x] = new Color32((byte)(r / area), (byte)(g / area), (byte)(b / area), 255);
                }
            }
            return dst;
        }

        static bool IsBlank(Color32[] pixels)
        {
            if (pixels.Length == 0) return true;
            Color32 first = pixels[0];
            // Sample rather than scan every pixel; a real frame varies almost everywhere.
            for (int i = 0; i < pixels.Length; i += 997)
            {
                Color32 c = pixels[i];
                if (c.r != first.r || c.g != first.g || c.b != first.b) return false;
            }
            return true;
        }
    }
}
