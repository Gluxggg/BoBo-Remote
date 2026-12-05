namespace DualRemote
{
    /// <summary>内置串流解码器与 HUD 共用的实时性能快照。</summary>
    internal sealed class NativeStreamStats
    {
        internal double Fps;
        internal double DecodedFps;
        internal double DisplayedFps;
        internal bool HasDxgiDisplayStats;
        internal double FrameIntervalP50Ms;
        internal double FrameIntervalP95Ms;
        internal double FrameIntervalP99Ms;
        internal double FrameIntervalMaxMs;
        internal long PacingSkippedFrames;
        internal long DwmReplacedFrames;
        internal long StutterOver50Ms;
        internal int PacingMode; // 0=LowLatencyDirect, 1=SmoothPacing
        internal bool Chroma444Active;
        internal int TargetFps;
        internal int ConfirmedHostFps;
        internal int LocalDisplayHz;
        internal string ChromaFormat = "NV12 4:2:0";
        internal long TotalPresentedFrames;
        internal long TotalDecodedFrames;
        internal ulong LastPresentedTickMs;
        internal bool HasPresentedFrame;
        internal bool VideoStalled;
        internal double DecodeMs;
        internal double RenderMs;
        internal double QueueWaitMs;
        internal double MaxQueueWaitMs;
        internal double FrameTotalMs;
        internal int QueueDepth;
        internal int QueueBytes;
        internal bool WaitingForKeyframe;
        internal long DecodeDroppedFrames;
        internal long DecodeQueueResets;
        internal double RttMs;
        internal double JitterMs;
        internal double PacketLossPct;
        internal int FecRecoveredPackets;
        internal int NackRecoveredPackets;
        internal int DroppedIncompleteFrames;
        internal int BitrateKbps;
        internal int TargetBitrateKbps;
        internal int EncoderBitrateKbps;
        internal int MeasuredSendKbps;
        internal int MeasuredRecvKbps;
        internal int UdpSendBufBytes;
        internal int UdpRecvBufBytes;
        internal int Width;
        internal int Height;
        internal string Codec = "H264";
        internal string Decoder = "D3D11VA";
        internal string Transport = "TCP+TLS";
        internal bool BandwidthLimited;
    }
}
