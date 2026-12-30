using System;
using UnityEngine;

namespace TvView
{
    // Sits behind the game's mixer. It hands the finished sound on to the TV and can silence the laptop meanwhile.
    internal sealed class SoundTap : MonoBehaviour
    {
        public volatile bool Silent;
        public volatile bool Live;
        public volatile bool LiveIsSilent; // the TV gets silence, so that its player goes on
        public Action<byte[]> OnBlock;

        private float level = 1;

        // Called on the sound thread, about 47 times a second. The blocks are stereo with 16 bits.
        private void OnAudioFilterRead(float[] data, int channels)
        {
            if (Live && OnBlock != null)
            {
                int frames = data.Length / channels;
                byte[] block = new byte[frames * 4];
                for (int frame = 0, to = 0; frame < frames && !LiveIsSilent; frame++)
                {
                    for (int side = 0; side < 2; side++, to += 2)
                    {
                        float value = data[frame * channels + Math.Min(side, channels - 1)] * 32767f;
                        int sample = (int)(value > 32767f ? 32767f : value < -32768f ? -32768f : value);
                        block[to] = (byte)sample;
                        block[to + 1] = (byte)(sample >> 8);
                    }
                }

                OnBlock(block);
            }

            float target = Silent ? 0 : 1;
            if (level == 1 && target == 1)
            {
                return;
            }

            float step = channels / (float)data.Length; // from loud to silent within one block
            for (int i = 0; i < data.Length; i += channels)
            {
                level = level < target ? Math.Min(target, level + step) : Math.Max(target, level - step);
                for (int channel = 0; channel < channels; channel++)
                {
                    data[i + channel] *= level;
                }
            }
        }
    }
}
