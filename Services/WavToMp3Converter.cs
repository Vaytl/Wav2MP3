using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using NAudio.Wave;
using NAudio.Lame;

namespace Wav2MP3.Services
{
    /// <summary>
    /// High-performance WAV to MP3 converter using native LAME encoder via NAudio.Lame.
    /// Supports all WAV formats: PCM 8/16/24/32-bit, IEEE Float 32/64-bit,
    /// WAVE_FORMAT_EXTENSIBLE (surround 5.0, 5.1, 7.1, etc.).
    /// Multichannel audio is automatically downmixed to stereo.
    /// </summary>
    public static class WavToMp3Converter
    {
        private const int BufferSize = 256 * 1024;
        private const int FramesPerChunk = 4096;

        private static LameConfig CreateConfig(int bitRate) => new LameConfig
        {
            BitRate = bitRate,
            Mode = MPEGMode.JointStereo,
            VBR = VBRMode.ABR,
            ABRRateKbps = bitRate
        };

        /// <summary>
        /// Convert a single WAV file to MP3.
        /// Handles all encodings (PCM, Float, Extensible) and any channel count.
        /// </summary>
        public static async Task ConvertAsync(
            string inputPath,
            string outputPath,
            int bitRate,
            IProgress<double>? progress = null,
            CancellationToken cancellationToken = default)
        {
            await Task.Run(() =>
            {
                using var reader = new WaveFileReader(inputPath);
                var config = CreateConfig(bitRate);
                var wf = reader.WaveFormat;
                var channels = wf.Channels;
                var sampleRate = wf.SampleRate;
                var bps = wf.BitsPerSample;
                var encoding = wf.Encoding;

                // Determine if we can pass raw bytes directly to LAME
                // (only standard PCM 16-bit, mono or stereo)
                bool canDirectPass = channels <= 2
                    && bps == 16
                    && (encoding == WaveFormatEncoding.Pcm);

                if (canDirectPass)
                {
                    ConvertDirect(reader, outputPath, config, progress, cancellationToken);
                }
                else
                {
                    // Universal path: read raw bytes → decode to float samples → downmix → 16-bit PCM → LAME
                    ConvertUniversal(reader, outputPath, config, progress, cancellationToken);
                }
            }, cancellationToken);
        }

        /// <summary>
        /// Fast direct path for standard 16-bit PCM mono/stereo.
        /// </summary>
        private static void ConvertDirect(
            WaveFileReader reader,
            string outputPath,
            LameConfig config,
            IProgress<double>? progress,
            CancellationToken cancellationToken)
        {
            using var writer = new LameMP3FileWriter(outputPath, reader.WaveFormat, config);

            var totalBytes = reader.Length;
            var bytesRead = 0L;
            var buffer = new byte[BufferSize];
            int read;

            while ((read = reader.Read(buffer, 0, buffer.Length)) > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                writer.Write(buffer, 0, read);
                bytesRead += read;

                var pct = totalBytes > 0 ? (double)bytesRead / totalBytes * 100.0 : 0;
                progress?.Report(pct);
            }

            writer.Flush();
            progress?.Report(100.0);
        }

        /// <summary>
        /// Universal conversion path. Handles:
        /// - Any encoding (PCM 8/16/24/32, Float 32/64, Extensible)
        /// - Any channel count (mono, stereo, 5.0, 5.1, 7.1, etc.)
        /// Decodes raw bytes to float[], downmixes to stereo, outputs 16-bit PCM to LAME.
        /// </summary>
        private static void ConvertUniversal(
            WaveFileReader reader,
            string outputPath,
            LameConfig config,
            IProgress<double>? progress,
            CancellationToken cancellationToken)
        {
            var wf = reader.WaveFormat;
            var channels = wf.Channels;
            var sampleRate = wf.SampleRate;
            var bps = wf.BitsPerSample;
            var bytesPerSample = bps / 8;
            var blockAlign = wf.BlockAlign; // bytes per frame (all channels)
            var outChannels = channels <= 2 ? channels : 2;

            // Determine actual sub-format encoding
            var isFloat = IsFloatEncoding(wf);

            // Output format: 16-bit PCM, stereo (or mono if source is mono)
            var outFormat = new WaveFormat(sampleRate, 16, outChannels);
            using var writer = new LameMP3FileWriter(outputPath, outFormat, config);

            var totalBytes = reader.Length;
            var bytesProcessed = 0L;

            // Read raw bytes in chunks of complete frames
            var rawBytesPerChunk = FramesPerChunk * blockAlign;
            var rawBuffer = new byte[rawBytesPerChunk];
            // Float buffer for one chunk of decoded samples (all channels)
            var floatBuffer = new float[FramesPerChunk * channels];
            // Output PCM buffer (stereo or mono, 16-bit)
            var outPcmBuffer = new byte[FramesPerChunk * outChannels * 2];

            int rawRead;
            while ((rawRead = reader.Read(rawBuffer, 0, rawBuffer.Length)) > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var framesRead = rawRead / blockAlign;

                // Decode raw bytes to float samples
                DecodeToFloat(rawBuffer, floatBuffer, framesRead, channels, bytesPerSample, isFloat);

                int outByteCount;
                if (channels <= 2)
                {
                    // Mono or stereo — just convert float to 16-bit PCM
                    outByteCount = FloatToPcm16(floatBuffer, outPcmBuffer, framesRead * channels);
                }
                else
                {
                    // Multichannel — downmix to stereo, then convert to 16-bit PCM
                    outByteCount = DownmixAndConvert(floatBuffer, outPcmBuffer, framesRead, channels);
                }

                writer.Write(outPcmBuffer, 0, outByteCount);

                bytesProcessed += rawRead;
                var pct = totalBytes > 0 ? (double)bytesProcessed / totalBytes * 100.0 : 0;
                progress?.Report(pct);
            }

            writer.Flush();
            progress?.Report(100.0);
        }

        /// <summary>
        /// Determine if the wave format uses IEEE float encoding.
        /// Handles both direct IeeeFloat encoding and Extensible sub-format.
        /// </summary>
        private static bool IsFloatEncoding(WaveFormat wf)
        {
            if (wf.Encoding == WaveFormatEncoding.IeeeFloat)
                return true;

            // For Extensible format, check the SubFormat GUID via BitsPerSample heuristic:
            // Extensible PCM typically has 16/24/32-bit with integer samples
            // Extensible Float has 32/64-bit. We check BlockAlign to determine.
            if (wf.Encoding == WaveFormatEncoding.Extensible)
            {
                // WaveFormatExtensible stores SubFormat GUID.
                // If it's float, bytesPerSample * channels should equal blockAlign
                // and bps is 32 or 64. But the safest way: try to read the SubFormat.
                // NAudio's WaveFormatExtraData doesn't expose SubFormat directly,
                // but we can check: if blockAlign / channels == 4 and bps == 32,
                // it could be either PCM or Float. Default to PCM for Extensible
                // (most multichannel WAVs are PCM). If parsing fails, we'll catch it.
                // 
                // Actually, we can try to check via WaveFormatExtensible if available.
                if (wf is WaveFormatExtensible wfe)
                {
                    // SubFormat GUID for IEEE Float: 00000003-0000-0010-8000-00aa00389b71
                    var floatGuid = new Guid("00000003-0000-0010-8000-00aa00389b71");
                    return wfe.SubFormat == floatGuid;
                }
            }

            return false;
        }

        /// <summary>
        /// Decode raw byte buffer to float samples.
        /// Supports PCM 8/16/24/32-bit and IEEE Float 32/64-bit.
        /// </summary>
        private static void DecodeToFloat(byte[] raw, float[] output, int frames, int channels, int bytesPerSample, bool isFloat)
        {
            var totalSamples = frames * channels;

            if (isFloat && bytesPerSample == 4)
            {
                // IEEE Float 32-bit
                for (int i = 0; i < totalSamples; i++)
                {
                    output[i] = BitConverter.ToSingle(raw, i * 4);
                }
            }
            else if (isFloat && bytesPerSample == 8)
            {
                // IEEE Float 64-bit
                for (int i = 0; i < totalSamples; i++)
                {
                    output[i] = (float)BitConverter.ToDouble(raw, i * 8);
                }
            }
            else if (bytesPerSample == 1)
            {
                // PCM 8-bit (unsigned)
                for (int i = 0; i < totalSamples; i++)
                {
                    output[i] = (raw[i] - 128) / 128f;
                }
            }
            else if (bytesPerSample == 2)
            {
                // PCM 16-bit (signed, little-endian)
                for (int i = 0; i < totalSamples; i++)
                {
                    var sample = (short)(raw[i * 2] | (raw[i * 2 + 1] << 8));
                    output[i] = sample / 32768f;
                }
            }
            else if (bytesPerSample == 3)
            {
                // PCM 24-bit (signed, little-endian)
                for (int i = 0; i < totalSamples; i++)
                {
                    var offset = i * 3;
                    int sample = raw[offset] | (raw[offset + 1] << 8) | (raw[offset + 2] << 16);
                    // Sign-extend from 24-bit
                    if (sample >= 0x800000) sample -= 0x1000000;
                    output[i] = sample / 8388608f;
                }
            }
            else if (bytesPerSample == 4)
            {
                // PCM 32-bit (signed, little-endian)
                for (int i = 0; i < totalSamples; i++)
                {
                    var sample = BitConverter.ToInt32(raw, i * 4);
                    output[i] = sample / 2147483648f;
                }
            }
            else
            {
                // Unsupported — fill with silence
                Array.Clear(output, 0, totalSamples);
            }
        }

        /// <summary>
        /// Convert float samples to 16-bit PCM bytes (no channel change).
        /// Returns number of bytes written.
        /// </summary>
        private static int FloatToPcm16(float[] input, byte[] output, int sampleCount)
        {
            int byteIndex = 0;
            for (int i = 0; i < sampleCount; i++)
            {
                var clamped = Math.Clamp(input[i], -1f, 1f);
                var pcm = (short)(clamped * 32767f);
                output[byteIndex++] = (byte)(pcm & 0xFF);
                output[byteIndex++] = (byte)((pcm >> 8) & 0xFF);
            }
            return byteIndex;
        }

        /// <summary>
        /// Downmix multichannel float samples to stereo and convert to 16-bit PCM.
        /// Standard ITU-R BS.775 downmix coefficients.
        /// Returns number of bytes written.
        /// </summary>
        private static int DownmixAndConvert(float[] input, byte[] output, int frames, int channels)
        {
            int byteIndex = 0;

            for (int i = 0; i < frames; i++)
            {
                var offset = i * channels;
                float left, right;

                switch (channels)
                {
                    case 3:
                        // LCR or 2.1: FL FR FC
                        left = input[offset] + 0.707f * input[offset + 2];
                        right = input[offset + 1] + 0.707f * input[offset + 2];
                        break;
                    case 4:
                        // Quad: FL FR RL RR
                        left = input[offset] + 0.707f * input[offset + 2];
                        right = input[offset + 1] + 0.707f * input[offset + 3];
                        break;
                    case 5:
                        // 5.0: FL FR FC RL RR
                        left = input[offset] + 0.707f * input[offset + 2] + 0.707f * input[offset + 3];
                        right = input[offset + 1] + 0.707f * input[offset + 2] + 0.707f * input[offset + 4];
                        break;
                    case 6:
                        // 5.1: FL FR FC LFE RL RR
                        left = input[offset] + 0.707f * input[offset + 2] + 0.707f * input[offset + 4] + 0.5f * input[offset + 3];
                        right = input[offset + 1] + 0.707f * input[offset + 2] + 0.707f * input[offset + 5] + 0.5f * input[offset + 3];
                        break;
                    case 8:
                        // 7.1: FL FR FC LFE RL RR SL SR
                        left = input[offset] + 0.707f * input[offset + 2] + 0.707f * input[offset + 4] + 0.707f * input[offset + 6] + 0.5f * input[offset + 3];
                        right = input[offset + 1] + 0.707f * input[offset + 2] + 0.707f * input[offset + 5] + 0.707f * input[offset + 7] + 0.5f * input[offset + 3];
                        break;
                    default:
                        // Generic: split evenly
                        left = 0f;
                        right = 0f;
                        for (int ch = 0; ch < channels; ch++)
                        {
                            if (ch % 2 == 0) left += input[offset + ch];
                            else right += input[offset + ch];
                        }
                        var norm = Math.Max(1f, channels / 2f);
                        left /= norm;
                        right /= norm;
                        break;
                }

                left = Math.Clamp(left, -1f, 1f);
                right = Math.Clamp(right, -1f, 1f);

                var leftPcm = (short)(left * 32767f);
                var rightPcm = (short)(right * 32767f);

                output[byteIndex++] = (byte)(leftPcm & 0xFF);
                output[byteIndex++] = (byte)((leftPcm >> 8) & 0xFF);
                output[byteIndex++] = (byte)(rightPcm & 0xFF);
                output[byteIndex++] = (byte)((rightPcm >> 8) & 0xFF);
            }

            return byteIndex;
        }

        /// <summary>
        /// Get the duration of a WAV file.
        /// </summary>
        public static TimeSpan GetDuration(string filePath)
        {
            try
            {
                using var reader = new WaveFileReader(filePath);
                return reader.TotalTime;
            }
            catch
            {
                return TimeSpan.Zero;
            }
        }

        /// <summary>
        /// Format file size to human-readable string.
        /// </summary>
        public static string FormatFileSize(long bytes)
        {
            string[] suffixes = { "B", "KB", "MB", "GB" };
            int order = 0;
            double size = bytes;
            while (size >= 1024 && order < suffixes.Length - 1)
            {
                order++;
                size /= 1024;
            }
            return $"{size:0.##} {suffixes[order]}";
        }
    }
}
