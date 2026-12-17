using System;
using System.Buffers;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace Jellyfin.Plugin.TzevaAdom.Analysis;

/// <summary>Receives a chunk of decoded samples. The span is only valid during the call.</summary>
/// <param name="samples">Mono 16 kHz samples.</param>
public delegate void SamplesHandler(ReadOnlySpan<float> samples);

/// <summary>Decodes one audio track to 16 kHz mono float samples with ffmpeg.</summary>
public static class AudioDecoder
{
    /// <summary>Sample rate the decoder produces.</summary>
    public const int SampleRate = 16000;

    /// <summary>Builds the ffmpeg arguments that write the track as raw f32le samples to stdout.</summary>
    /// <param name="path">Media file.</param>
    /// <param name="streamIndex">Absolute stream index, or null for the first audio stream.</param>
    /// <param name="threads">ffmpeg thread count.</param>
    public static List<string> Arguments(string path, int? streamIndex, int threads)
    {
        return
        [
            "-nostdin", "-hide_banner", "-loglevel", "error",
            "-threads", threads.ToString(CultureInfo.InvariantCulture),
            "-i", path,
            "-map", streamIndex is { } i ? "0:" + i.ToString(CultureInfo.InvariantCulture) : "0:a:0",
            "-vn", "-sn", "-dn", "-ac", "1", "-ar", SampleRate.ToString(CultureInfo.InvariantCulture), "-f", "f32le", "pipe:1",
        ];
    }

    /// <summary>Runs ffmpeg and passes the decoded samples to <paramref name="onSamples"/> as they arrive.</summary>
    /// <param name="ffmpegPath">ffmpeg executable.</param>
    /// <param name="arguments">Arguments from <see cref="Arguments"/>.</param>
    /// <param name="onSamples">Receives the samples.</param>
    /// <param name="beforeRead">Awaited before each read, for example to pause; may be null.</param>
    /// <param name="cancellationToken">Cancels decoding and kills ffmpeg.</param>
    public static async Task DecodeAsync(
        string ffmpegPath,
        IEnumerable<string> arguments,
        SamplesHandler onSamples,
        Func<CancellationToken, Task>? beforeRead,
        CancellationToken cancellationToken)
    {
        var psi = new ProcessStartInfo(ffmpegPath)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var a in arguments)
        {
            psi.ArgumentList.Add(a);
        }

        using var process = new Process { StartInfo = psi };
        process.Start();
        try
        {
            process.PriorityClass = ProcessPriorityClass.BelowNormal;
        }
        catch (Exception)
        {
            // Not allowed on every platform; ignore.
        }

        var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);
        var byteBuf = ArrayPool<byte>.Shared.Rent(65536);
        var carry = 0;
        try
        {
            await using var stdout = process.StandardOutput.BaseStream;
            while (true)
            {
                if (beforeRead is not null)
                {
                    await beforeRead(cancellationToken).ConfigureAwait(false);
                }

                var read = await stdout.ReadAsync(byteBuf.AsMemory(carry, byteBuf.Length - carry), cancellationToken).ConfigureAwait(false);
                if (read == 0)
                {
                    break;
                }

                carry = Deliver(byteBuf, carry + read, onSamples);
            }

            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            if (process.ExitCode != 0)
            {
                throw new InvalidOperationException("ffmpeg failed: " + (await stderrTask.ConfigureAwait(false)).Trim());
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(byteBuf);
            if (!process.HasExited)
            {
                process.Kill(true);
            }
        }
    }

    /// <summary>Passes the whole floats in the buffer on and moves any partial float to the front.</summary>
    /// <returns>Bytes left over at the front of the buffer.</returns>
    private static int Deliver(byte[] buffer, int total, SamplesHandler onSamples)
    {
        var whole = total / sizeof(float) * sizeof(float);
        onSamples(MemoryMarshal.Cast<byte, float>(buffer.AsSpan(0, whole)));
        var carry = total - whole;
        Array.Copy(buffer, whole, buffer, 0, carry);
        return carry;
    }
}
