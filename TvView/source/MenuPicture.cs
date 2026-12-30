using System;
using System.Collections;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

namespace TvView
{
    // The game's own picture for the song list and the menus, and the music video while singing: taken at the end of a frame, scaled, and compressed
    // on another thread.
    internal sealed class MenuPicture : MonoBehaviour
    {
        public Bridge Bridge;
        public bool Wanted;
        public Texture Film; // the music video, or null for the whole picture of the game
        public string LastError;

        private RenderTexture full;
        private RenderTexture small;
        private float next;
        private int busy;
        private ulong lastSum;
        private volatile bool again;

        private void OnEnable()
        {
            StartCoroutine(Capture());
        }

        // Send the next picture even if nothing has changed.
        public void Again()
        {
            again = true;
        }

        private IEnumerator Capture()
        {
            WaitForEndOfFrame endOfFrame = new();
            while (true)
            {
                yield return endOfFrame;
                if (!Wanted || busy >= 2 || Time.unscaledTime < next || !Bridge.HasRoomForPicture())
                {
                    continue;
                }

                Texture film = Film;
                (int lines, int quality, float perSecond) = film != null
                    ? (int.TryParse(Bridge.Settings.videoLines, out int size) ? size : 480, 80, float.TryParse(Bridge.Settings.videoPerSecond, out float rate) ? rate : 10)
                    : Bridge.Settings.menuPicture switch
                    {
                        "small" => (540, 70, 20f),
                        "good" => (720, 80, 25f),
                        _ => (1080, 90, 30f),
                    };
                next = Mathf.Max(next + 1 / perSecond, Time.unscaledTime);
                try
                {
                    Take(film, lines, quality);
                }
                catch (Exception ex)
                {
                    if (LastError != ex.Message)
                    {
                        LastError = ex.Message;
                        Debug.LogException(ex);
                    }
                }
            }
        }

        private void Take(Texture film, int lines, int quality)
        {
            int fullWidth = film != null ? film.width : Screen.width;
            int fullHeight = film != null ? film.height : Screen.height;
            int height = Mathf.Min(lines, fullHeight);
            int width = fullWidth * height / fullHeight;
            Prepare(ref small, width, height);
            if (film != null)
            {
                Graphics.Blit(film, small);
            }
            else
            {
                Prepare(ref full, fullWidth, fullHeight);
                ScreenCapture.CaptureScreenshotIntoRenderTexture(full);
                Graphics.Blit(full, small);
            }

            busy++;
            AsyncGPUReadback.Request(small, 0, TextureFormat.RGBA32, request => Compress(request, width, height, quality, film != null));
        }

        private static void Prepare(ref RenderTexture texture, int width, int height)
        {
            if (texture != null && texture.width == width && texture.height == height)
            {
                return;
            }

            if (texture != null)
            {
                texture.Release();
                Destroy(texture);
            }

            texture = new RenderTexture(width, height, 0, RenderTextureFormat.ARGB32) { filterMode = FilterMode.Bilinear };
            texture.Create();
        }

        private async void Compress(AsyncGPUReadbackRequest request, int width, int height, int quality, bool isFilm)
        {
            try
            {
                if (request.hasError)
                {
                    LastError = "no picture from the graphics card";
                    return;
                }

                byte[] pixels = request.GetData<byte>().ToArray();
                double takenAt = Clock.NowMs;
                byte[] message = await Task.Run(() =>
                {
                    ulong sum = Sum(pixels);
                    if (sum == lastSum && !again)
                    {
                        return null;
                    }

                    lastSum = sum;
                    again = false;
                    byte[] jpeg = ImageConversion.EncodeArrayToJPG(pixels, GraphicsFormat.R8G8B8A8_SRGB, (uint)width, (uint)height, 0, quality);
                    byte[] result = new byte[16 + jpeg.Length];
                    result[0] = (byte)(isFilm ? 4 : 2);
                    BitConverter.GetBytes(takenAt).CopyTo(result, 8);
                    Buffer.BlockCopy(jpeg, 0, result, 16, jpeg.Length);
                    return result;
                });
                if (message != null && Wanted && isFilm == (Film != null))
                {
                    Bridge.SendPicture(message);
                }
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                Debug.LogException(ex);
            }
            finally
            {
                busy--;
            }
        }

        private static ulong Sum(byte[] pixels)
        {
            ulong sum = 14695981039346656037;
            foreach (ulong it in MemoryMarshal.Cast<byte, ulong>(pixels))
            {
                sum = (sum ^ it) * 1099511628211;
            }

            return sum;
        }

        private void OnDestroy()
        {
            Wanted = false;
            foreach (RenderTexture texture in new[] { full, small })
            {
                if (texture != null)
                {
                    texture.Release();
                    Destroy(texture);
                }
            }
        }
    }
}
