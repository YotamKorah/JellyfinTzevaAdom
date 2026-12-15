using System;
using System.Runtime.InteropServices;

namespace Jellyfin.Plugin.TzevaAdom.Detection;

/// <summary>
/// Runs YAMNet (MediaPipe TFLite build) through the LiteRT C API, loaded at runtime from a downloaded native library.
/// </summary>
public sealed unsafe class LiteRtYamnetDetector : ISoundEventDetector
{
    /// <summary>Samples per YAMNet window (0.975 s at 16 kHz).</summary>
    public const int WindowSamples = 15600;

    /// <summary>Number of AudioSet classes YAMNet outputs.</summary>
    public const int ClassCount = 521;

    private readonly IntPtr _lib;
    private readonly IntPtr _env;
    private readonly IntPtr _model;
    private readonly IntPtr _options;
    private readonly IntPtr _compiled;
    private readonly float* _input;
    private readonly float* _output;
    private readonly int _outputCount;
    private readonly IntPtr _inputBuffer;
    private readonly IntPtr _outputBuffer;
    private readonly Api _api;
    private bool _disposed;

    /// <summary>
    /// Initializes a new instance of the <see cref="LiteRtYamnetDetector"/> class.
    /// </summary>
    /// <param name="nativeLibraryPath">Full path to libLiteRt.so / libLiteRt.dll.</param>
    /// <param name="modelPath">Full path to yamnet.tflite.</param>
    public LiteRtYamnetDetector(string nativeLibraryPath, string modelPath)
    {
        _lib = NativeLibrary.Load(nativeLibraryPath);
        _api = new Api(_lib);

        IntPtr env, model, options, compiled, signature, inTensor, outTensor;
        Check(_api.CreateEnvironment(0, IntPtr.Zero, &env), "CreateEnvironment");
        _env = env;
        var pathPtr = Marshal.StringToCoTaskMemUTF8(modelPath);
        try
        {
            Check(_api.CreateModelFromFile(_env, pathPtr, &model), "CreateModelFromFile");
        }
        finally
        {
            Marshal.FreeCoTaskMem(pathPtr);
        }

        _model = model;
        Check(_api.CreateOptions(&options), "CreateOptions");
        _options = options;
        Check(_api.SetOptionsHardwareAccelerators(_options, 1 /* CPU */), "SetOptionsHardwareAccelerators");
        Check(_api.CreateCompiledModel(_env, _model, _options, &compiled), "CreateCompiledModel");
        _compiled = compiled;

        Check(_api.GetModelSignature(_model, 0, &signature), "GetModelSignature");
        Check(_api.GetSignatureInputTensorByIndex(signature, 0, &inTensor), "GetSignatureInputTensorByIndex");
        Check(_api.GetSignatureOutputTensorByIndex(signature, 0, &outTensor), "GetSignatureOutputTensorByIndex");

        var inType = stackalloc byte[RankedTensorTypeSize];
        var outType = stackalloc byte[RankedTensorTypeSize];
        Check(_api.GetRankedTensorType(inTensor, (IntPtr)inType), "GetRankedTensorType(in)");
        Check(_api.GetRankedTensorType(outTensor, (IntPtr)outType), "GetRankedTensorType(out)");

        var inElements = ElementCount(inType);
        var outElements = ElementCount(outType);
        if (inElements != WindowSamples)
        {
            throw new InvalidOperationException($"Unexpected YAMNet input size {inElements}, expected {WindowSamples}.");
        }

        if (outElements != ClassCount)
        {
            throw new InvalidOperationException($"Unexpected YAMNet output size {outElements}, expected {ClassCount}.");
        }

        // LiteRT requires host buffers aligned to LITERT_HOST_MEMORY_BUFFER_ALIGNMENT (64).
        _outputCount = outElements;
        _input = (float*)NativeMemory.AlignedAlloc((nuint)(WindowSamples * sizeof(float)), 64);
        _output = (float*)NativeMemory.AlignedAlloc((nuint)(outElements * sizeof(float)), 64);
        IntPtr inBuf, outBuf;
        Check(_api.CreateTensorBufferFromHostMemory((IntPtr)inType, (IntPtr)_input, (nuint)(WindowSamples * sizeof(float)), IntPtr.Zero, &inBuf), "CreateTensorBuffer(in)");
        Check(_api.CreateTensorBufferFromHostMemory((IntPtr)outType, (IntPtr)_output, (nuint)(outElements * sizeof(float)), IntPtr.Zero, &outBuf), "CreateTensorBuffer(out)");
        _inputBuffer = inBuf;
        _outputBuffer = outBuf;
    }

    // LiteRtRankedTensorType: element_type (4) + LiteRtLayout { bitfield rank (4), int32 dims[8], uint32 strides[8] } = 72 bytes.
    private const int RankedTensorTypeSize = 72;

    /// <inheritdoc />
    public string Name => "yamnet-litert";

    /// <inheritdoc />
    public int WindowSampleCount => WindowSamples;

    /// <inheritdoc />
    public int SampleRate => 16000;

    /// <inheritdoc />
    public void Classify(ReadOnlySpan<float> window, Span<float> scores)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (window.Length != WindowSamples)
        {
            throw new ArgumentException($"Window must have {WindowSamples} samples.", nameof(window));
        }

        window.CopyTo(new Span<float>(_input, WindowSamples));
        var ins = _inputBuffer;
        var outs = _outputBuffer;
        Check(_api.RunCompiledModel(_compiled, 0, 1, &ins, 1, &outs), "RunCompiledModel");
        new ReadOnlySpan<float>(_output, Math.Min(scores.Length, _outputCount)).CopyTo(scores);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _api.DestroyTensorBuffer(_inputBuffer);
        _api.DestroyTensorBuffer(_outputBuffer);
        _api.DestroyCompiledModel(_compiled);
        _api.DestroyOptions(_options);
        _api.DestroyModel(_model);
        _api.DestroyEnvironment(_env);
        NativeMemory.AlignedFree(_input);
        NativeMemory.AlignedFree(_output);
        // The native library stays loaded for the process lifetime; unloading LiteRT is not safe.
    }

    private static int ElementCount(byte* rankedType)
    {
        var rank = (int)(*(uint*)(rankedType + 4) & 0x7F);
        var dims = (int*)(rankedType + 8);
        var n = 1;
        for (var i = 0; i < rank; i++)
        {
            n *= dims[i];
        }

        return n;
    }

    private static void Check(int status, string call)
    {
        if (status != 0)
        {
            throw new InvalidOperationException($"LiteRT {call} failed with status {status}.");
        }
    }

    private sealed class Api
    {
        public Api(IntPtr lib)
        {
            IntPtr F(string name) => NativeLibrary.GetExport(lib, "LiteRt" + name);
            CreateEnvironment = (delegate* unmanaged[Cdecl]<int, IntPtr, IntPtr*, int>)F("CreateEnvironment");
            CreateModelFromFile = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr*, int>)F("CreateModelFromFile");
            CreateOptions = (delegate* unmanaged[Cdecl]<IntPtr*, int>)F("CreateOptions");
            SetOptionsHardwareAccelerators = (delegate* unmanaged[Cdecl]<IntPtr, int, int>)F("SetOptionsHardwareAccelerators");
            CreateCompiledModel = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr, IntPtr*, int>)F("CreateCompiledModel");
            GetModelSignature = (delegate* unmanaged[Cdecl]<IntPtr, nuint, IntPtr*, int>)F("GetModelSignature");
            GetSignatureInputTensorByIndex = (delegate* unmanaged[Cdecl]<IntPtr, nuint, IntPtr*, int>)F("GetSignatureInputTensorByIndex");
            GetSignatureOutputTensorByIndex = (delegate* unmanaged[Cdecl]<IntPtr, nuint, IntPtr*, int>)F("GetSignatureOutputTensorByIndex");
            GetRankedTensorType = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, int>)F("GetRankedTensorType");
            CreateTensorBufferFromHostMemory = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, nuint, IntPtr, IntPtr*, int>)F("CreateTensorBufferFromHostMemory");
            RunCompiledModel = (delegate* unmanaged[Cdecl]<IntPtr, nuint, nuint, IntPtr*, nuint, IntPtr*, int>)F("RunCompiledModel");
            DestroyTensorBuffer = (delegate* unmanaged[Cdecl]<IntPtr, void>)F("DestroyTensorBuffer");
            DestroyCompiledModel = (delegate* unmanaged[Cdecl]<IntPtr, void>)F("DestroyCompiledModel");
            DestroyOptions = (delegate* unmanaged[Cdecl]<IntPtr, void>)F("DestroyOptions");
            DestroyModel = (delegate* unmanaged[Cdecl]<IntPtr, void>)F("DestroyModel");
            DestroyEnvironment = (delegate* unmanaged[Cdecl]<IntPtr, void>)F("DestroyEnvironment");
        }

        public delegate* unmanaged[Cdecl]<int, IntPtr, IntPtr*, int> CreateEnvironment { get; }

        public delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr*, int> CreateModelFromFile { get; }

        public delegate* unmanaged[Cdecl]<IntPtr*, int> CreateOptions { get; }

        public delegate* unmanaged[Cdecl]<IntPtr, int, int> SetOptionsHardwareAccelerators { get; }

        public delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr, IntPtr*, int> CreateCompiledModel { get; }

        public delegate* unmanaged[Cdecl]<IntPtr, nuint, IntPtr*, int> GetModelSignature { get; }

        public delegate* unmanaged[Cdecl]<IntPtr, nuint, IntPtr*, int> GetSignatureInputTensorByIndex { get; }

        public delegate* unmanaged[Cdecl]<IntPtr, nuint, IntPtr*, int> GetSignatureOutputTensorByIndex { get; }

        public delegate* unmanaged[Cdecl]<IntPtr, IntPtr, int> GetRankedTensorType { get; }

        public delegate* unmanaged[Cdecl]<IntPtr, IntPtr, nuint, IntPtr, IntPtr*, int> CreateTensorBufferFromHostMemory { get; }

        public delegate* unmanaged[Cdecl]<IntPtr, nuint, nuint, IntPtr*, nuint, IntPtr*, int> RunCompiledModel { get; }

        public delegate* unmanaged[Cdecl]<IntPtr, void> DestroyTensorBuffer { get; }

        public delegate* unmanaged[Cdecl]<IntPtr, void> DestroyCompiledModel { get; }

        public delegate* unmanaged[Cdecl]<IntPtr, void> DestroyOptions { get; }

        public delegate* unmanaged[Cdecl]<IntPtr, void> DestroyModel { get; }

        public delegate* unmanaged[Cdecl]<IntPtr, void> DestroyEnvironment { get; }
    }
}
