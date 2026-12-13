using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using RegimentsTacticalOrders;

namespace Regiments.BlackBoxTacView
{
    internal enum eRbbUnitRole : byte
    {
        Unknown = 0,
        Tank = 1,
        MechanizedInfantry = 2,
        Infantry = 3,
        Recon = 4,
        AntiAir = 5,
        Artillery = 6,
        Helicopter = 7,
        FixedWing = 8,
        Headquarters = 9,
        Supply = 10,
        Atgm = 11
    }

    internal enum eRbbBallisticCategory : byte
    {
        KineticSabot = 0,
        Atgm = 1,
        HighExplosive = 2,
        AntiAir = 3,
        SmallArms = 4
    }

    internal enum eRbbCombatEventKind : byte
    {
        DamageHit = 0,
        UnitKill = 1,
        PlatoonWiped = 2,
        ArtilleryImpact = 3,
        AirDowned = 4
    }

    internal readonly struct RbbTickPose
    {
        public readonly Float2 Position;
        public readonly float AltitudeMeters;
        public readonly float HeadingDeg;
        public readonly float HealthRatio;
        public readonly float SuppressionRatio;
        public readonly bool WasSpottedByPlayerAtTick;
        public readonly bool IsAlive;
        public readonly bool IsPresent;

        public RbbTickPose(
            Float2 position,
            float altitudeMeters,
            float headingDeg,
            float healthRatio,
            float suppressionRatio,
            bool wasSpottedByPlayerAtTick,
            bool isAlive,
            bool isPresent = true)
        {
            Position = position;
            AltitudeMeters = altitudeMeters;
            HeadingDeg = headingDeg;
            HealthRatio = healthRatio;
            SuppressionRatio = suppressionRatio;
            WasSpottedByPlayerAtTick = wasSpottedByPlayerAtTick;
            IsAlive = isAlive;
            IsPresent = isPresent;
        }
    }

    internal sealed class RbbUnitTrack
    {
        public readonly int UnitId;
        public readonly string Callsign;
        public readonly bool IsFriendlyToPlayer;
        public readonly eRbbUnitRole Role;
        public readonly bool IsAirUnit;
        public readonly RbbTickPose[] Ticks;

        public RbbUnitTrack(
            int unitId,
            string callsign,
            bool isFriendlyToPlayer,
            eRbbUnitRole role,
            bool isAirUnit,
            RbbTickPose[] ticks)
        {
            UnitId = unitId;
            Callsign = callsign ?? string.Empty;
            IsFriendlyToPlayer = isFriendlyToPlayer;
            Role = role;
            IsAirUnit = isAirUnit;
            Ticks = ticks ?? Array.Empty<RbbTickPose>();
        }
    }

    internal readonly struct RbbCombatEvent
    {
        public readonly float TimeSec;
        public readonly eRbbCombatEventKind Kind;
        public readonly eRbbBallisticCategory BallisticCategory;
        public readonly int ShooterUnitId;
        public readonly int TargetUnitId;
        public readonly bool IsShooterFriendlyToPlayer;
        public readonly bool IsTargetFriendlyToPlayer;
        public readonly bool WasShooterSpotted;
        public readonly bool WasTargetSpotted;
        public readonly bool HasShooterOrigin;
        public readonly Float2 ShooterPos;
        public readonly float ShooterAltMeters;
        public readonly Float2 TargetPos;
        public readonly float TargetAltMeters;
        public readonly float DamageAmount;

        public RbbCombatEvent(
            float timeSec,
            eRbbCombatEventKind kind,
            eRbbBallisticCategory ballisticCategory,
            int shooterUnitId,
            int targetUnitId,
            bool isShooterFriendlyToPlayer,
            bool isTargetFriendlyToPlayer,
            bool wasShooterSpotted,
            bool wasTargetSpotted,
            bool hasShooterOrigin,
            Float2 shooterPos,
            float shooterAltMeters,
            Float2 targetPos,
            float targetAltMeters,
            float damageAmount)
        {
            TimeSec = timeSec;
            Kind = kind;
            BallisticCategory = ballisticCategory;
            ShooterUnitId = shooterUnitId;
            TargetUnitId = targetUnitId;
            IsShooterFriendlyToPlayer = isShooterFriendlyToPlayer;
            IsTargetFriendlyToPlayer = isTargetFriendlyToPlayer;
            WasShooterSpotted = wasShooterSpotted;
            WasTargetSpotted = wasTargetSpotted;
            HasShooterOrigin = hasShooterOrigin;
            ShooterPos = hasShooterOrigin ? shooterPos : Float2.Zero;
            ShooterAltMeters = hasShooterOrigin ? shooterAltMeters : 0f;
            TargetPos = targetPos;
            TargetAltMeters = targetAltMeters;
            DamageAmount = damageAmount;
        }

        public RbbCombatEvent WithMaskedShooterOrigin()
        {
            return new RbbCombatEvent(
                timeSec: TimeSec,
                kind: Kind,
                ballisticCategory: BallisticCategory,
                shooterUnitId: -1,
                targetUnitId: TargetUnitId,
                isShooterFriendlyToPlayer: IsShooterFriendlyToPlayer,
                isTargetFriendlyToPlayer: IsTargetFriendlyToPlayer,
                wasShooterSpotted: WasShooterSpotted,
                wasTargetSpotted: WasTargetSpotted,
                hasShooterOrigin: false,
                shooterPos: Float2.Zero,
                shooterAltMeters: 0f,
                targetPos: TargetPos,
                targetAltMeters: TargetAltMeters,
                damageAmount: DamageAmount);
        }
    }

    internal sealed class RbbKeyframeChunk
    {
        public static readonly Float2 DefaultBoundsMin = new Float2(-8192f, -8192f);
        public static readonly Float2 DefaultBoundsSize = new Float2(16384f, 16384f);

        public readonly int ChunkIndex;
        public readonly float StartTimeSec;
        public readonly float TickIntervalSec;
        public readonly int TickCount;
        public readonly Float2 BoundsMin;
        public readonly Float2 BoundsSize;
        public readonly IReadOnlyList<RbbUnitTrack> Tracks;
        public readonly IReadOnlyList<RbbCombatEvent> Events;

        public float DurationSec => TickCount * TickIntervalSec;
        public float EndTimeSec => StartTimeSec + DurationSec;

        public RbbKeyframeChunk(
            int chunkIndex,
            float startTimeSec,
            float tickIntervalSec,
            int tickCount,
            IReadOnlyList<RbbUnitTrack> tracks,
            IReadOnlyList<RbbCombatEvent> events)
            : this(chunkIndex, startTimeSec, tickIntervalSec, tickCount, DefaultBoundsMin, DefaultBoundsSize, tracks, events)
        {
        }

        public RbbKeyframeChunk(
            int chunkIndex,
            float startTimeSec,
            float tickIntervalSec,
            int tickCount,
            Float2 boundsMin,
            Float2 boundsSize,
            IReadOnlyList<RbbUnitTrack> tracks,
            IReadOnlyList<RbbCombatEvent> events)
        {
            ChunkIndex = chunkIndex;
            StartTimeSec = startTimeSec;
            TickIntervalSec = tickIntervalSec > 0f ? tickIntervalSec : RbbTelemetryCodec.DefaultTickIntervalSec;
            TickCount = Math.Max(1, tickCount);
            BoundsMin = boundsMin;
            BoundsSize = new Float2(
                boundsSize.X > 1f ? boundsSize.X : DefaultBoundsSize.X,
                boundsSize.Z > 1f ? boundsSize.Z : DefaultBoundsSize.Z);
            Tracks = tracks ?? Array.Empty<RbbUnitTrack>();
            Events = events ?? Array.Empty<RbbCombatEvent>();
        }
    }

    internal readonly struct RbbUnitPoseSnapshot
    {
        public readonly int UnitId;
        public readonly string Callsign;
        public readonly bool IsFriendlyToPlayer;
        public readonly eRbbUnitRole Role;
        public readonly bool IsAirUnit;
        public readonly Float2 Position;
        public readonly float AltitudeMeters;
        public readonly float HeadingDeg;
        public readonly float HealthRatio;
        public readonly float SuppressionRatio;
        public readonly bool WasSpottedByPlayerAtTick;
        public readonly bool IsAlive;

        public RbbUnitPoseSnapshot(
            int unitId,
            string callsign,
            bool isFriendlyToPlayer,
            eRbbUnitRole role,
            bool isAirUnit,
            Float2 position,
            float altitudeMeters,
            float headingDeg,
            float healthRatio,
            float suppressionRatio,
            bool wasSpottedByPlayerAtTick,
            bool isAlive)
        {
            UnitId = unitId;
            Callsign = callsign;
            IsFriendlyToPlayer = isFriendlyToPlayer;
            Role = role;
            IsAirUnit = isAirUnit;
            Position = position;
            AltitudeMeters = altitudeMeters;
            HeadingDeg = headingDeg;
            HealthRatio = healthRatio;
            SuppressionRatio = suppressionRatio;
            WasSpottedByPlayerAtTick = wasSpottedByPlayerAtTick;
            IsAlive = isAlive;
        }
    }

    internal sealed class RbbFrameSnapshot
    {
        public readonly float TimeSec;
        public readonly bool RevealsUnspottedEnemies;
        public readonly IReadOnlyList<RbbUnitPoseSnapshot> Units;
        public readonly IReadOnlyList<RbbCombatEvent> Events;

        public RbbFrameSnapshot(
            float timeSec,
            bool revealsUnspottedEnemies,
            IReadOnlyList<RbbUnitPoseSnapshot> units,
            IReadOnlyList<RbbCombatEvent> events)
        {
            TimeSec = timeSec;
            RevealsUnspottedEnemies = revealsUnspottedEnemies;
            Units = units ?? Array.Empty<RbbUnitPoseSnapshot>();
            Events = events ?? Array.Empty<RbbCombatEvent>();
        }
    }

    /// <summary>
    /// Pure System.* chunked binary telemetry codec (.rbb, magic "RBB1").
    /// Encodes 5.0s (50-tick at 10 Hz) keyframe+delta chunks using uint16 quantized XZ coordinates,
    /// stationary RLE delta-skipping, sbyte small-motion deltas, DeflateStream compression, and
    /// IEEE 802.3 CRC32 validation so truncated files on crash/Alt+F4 recover all flushed 5s chunks cleanly.
    /// </summary>
    internal static class RbbTelemetryCodec
    {
        public const byte Magic0 = (byte)'R';
        public const byte Magic1 = (byte)'B';
        public const byte Magic2 = (byte)'B';
        public const byte Magic3 = (byte)'1';
        public const byte FormatVersion = 1;

        public const float DefaultTickIntervalSec = 0.1f;
        public const int DefaultTicksPerChunk = 50;
        public const float DefaultChunkDurationSec = 5.0f;
        public const int DefaultMaxReplayFiles = 25;

        private const int FrameHeaderBytes = 13; // 4B magic + 1B version + 4B compressedLength + 4B crc32
        private const int MaxChunkCompressedBytes = 16 * 1024 * 1024;
        private const int MaxTracksPerChunk = 4096;
        private const int MaxTicksPerChunk = 2048;
        private const int MaxEventsPerChunk = 16384;

        private const byte DeltaSmallXzBit = 0x01;
        private const byte DeltaFullXzBit = 0x02;
        private const byte DeltaAltBit = 0x04;
        private const byte DeltaHeadingBit = 0x08;
        private const byte DeltaHealthBit = 0x10;
        private const byte DeltaSuppressionBit = 0x20;
        private const byte DeltaDynFlagsBit = 0x40;
        private const byte StationaryRleBit = 0x80;

        private static readonly uint[] Crc32Table = BuildCrc32Table();

        public static void EncodeChunk(RbbKeyframeChunk chunk, Stream output)
        {
            if (chunk == null)
                throw new ArgumentNullException(nameof(chunk));
            if (output == null)
                throw new ArgumentNullException(nameof(output));

            byte[] rawPayload;
            using (var rawStream = new MemoryStream(4096))
            {
                using (var writer = new BinaryWriter(rawStream, Encoding.UTF8, leaveOpen: true))
                {
                    WriteUncompressedChunkPayload(chunk, writer);
                }
                rawPayload = rawStream.ToArray();
            }

            byte[] compressedPayload;
            using (var compressedStream = new MemoryStream(Math.Max(256, rawPayload.Length / 2)))
            {
                using (var deflate = new DeflateStream(compressedStream, CompressionLevel.Optimal, leaveOpen: true))
                {
                    deflate.Write(rawPayload, 0, rawPayload.Length);
                }
                compressedPayload = compressedStream.ToArray();
            }

            uint crc32 = ComputeCrc32(compressedPayload, 0, compressedPayload.Length);

            byte[] header = new byte[FrameHeaderBytes];
            header[0] = Magic0;
            header[1] = Magic1;
            header[2] = Magic2;
            header[3] = Magic3;
            header[4] = FormatVersion;

            WriteInt32LittleEndian(header, 5, compressedPayload.Length);
            WriteUInt32LittleEndian(header, 9, crc32);

            output.Write(header, 0, FrameHeaderBytes);
            output.Write(compressedPayload, 0, compressedPayload.Length);
        }

        /// <summary>
        /// Review Focus #3: Reads all complete, CRC32-verified 5.0s chunks from <paramref name="input"/>.
        /// Stops cleanly at the last valid chunk boundary with 0 exceptions if trailing bytes were truncated
        /// or corrupted on an unexpected game exit / Alt+F4.
        /// </summary>
        public static List<RbbKeyframeChunk> ReadAllValidChunks(Stream input)
        {
            var chunks = new List<RbbKeyframeChunk>();
            if (input == null || !input.CanRead)
                return chunks;

            byte[] header = new byte[FrameHeaderBytes];

            while (true)
            {
                int headerRead = ReadExact(input, header, 0, FrameHeaderBytes);
                if (headerRead == 0)
                    break;
                if (headerRead < FrameHeaderBytes)
                    break; // Truncated frame header at EOF

                if (header[0] != Magic0 || header[1] != Magic1 || header[2] != Magic2 || header[3] != Magic3)
                    break;

                byte version = header[4];
                if (version != FormatVersion)
                    break;

                int compressedLen = ReadInt32LittleEndian(header, 5);
                if (compressedLen <= 0 || compressedLen > MaxChunkCompressedBytes)
                    break;

                uint expectedCrc = ReadUInt32LittleEndian(header, 9);

                byte[] compressedPayload = new byte[compressedLen];
                int payloadRead = ReadExact(input, compressedPayload, 0, compressedLen);
                if (payloadRead < compressedLen)
                    break; // Truncated compressed payload at EOF

                uint actualCrc = ComputeCrc32(compressedPayload, 0, compressedLen);
                if (actualCrc != expectedCrc)
                    break; // Corrupted tail chunk

                if (!TryDecodeCompressedChunk(compressedPayload, out RbbKeyframeChunk decodedChunk))
                    break;

                chunks.Add(decodedChunk);
            }

            return chunks;
        }

        /// <summary>
        /// Enforces the 25-file disk budget under BepInEx/data/BlackBoxReplays/ by deleting the oldest .rbb files.
        /// </summary>
        public static int PruneReplayDirectory(string directoryPath, int maxFilesToKeep = DefaultMaxReplayFiles)
        {
            if (string.IsNullOrWhiteSpace(directoryPath) || maxFilesToKeep < 1 || !Directory.Exists(directoryPath))
                return 0;

            var dir = new DirectoryInfo(directoryPath);
            FileInfo[] files = dir.GetFiles("*.rbb", SearchOption.TopDirectoryOnly);
            if (files.Length <= maxFilesToKeep)
                return 0;

            Array.Sort(files, (a, b) => a.LastWriteTimeUtc.CompareTo(b.LastWriteTimeUtc));
            int toDelete = files.Length - maxFilesToKeep;
            int deleted = 0;

            for (int i = 0; i < toDelete; i++)
            {
                try
                {
                    files[i].Delete();
                    deleted++;
                }
                catch (IOException)
                {
                    // Ignore locked active recording file
                }
                catch (UnauthorizedAccessException)
                {
                }
            }

            return deleted;
        }

        private static void WriteUncompressedChunkPayload(RbbKeyframeChunk chunk, BinaryWriter writer)
        {
            int tickCount = Math.Min(MaxTicksPerChunk, Math.Max(1, chunk.TickCount));
            int trackCount = Math.Min(MaxTracksPerChunk, chunk.Tracks.Count);
            int eventCount = Math.Min(MaxEventsPerChunk, chunk.Events.Count);

            Float2 bMin = chunk.BoundsMin;
            Float2 bSize = chunk.BoundsSize;

            writer.Write(chunk.ChunkIndex);
            writer.Write(chunk.StartTimeSec);
            writer.Write(chunk.TickIntervalSec);
            writer.Write((ushort)tickCount);
            writer.Write(bMin.X);
            writer.Write(bMin.Z);
            writer.Write(bSize.X);
            writer.Write(bSize.Z);
            writer.Write((ushort)trackCount);

            for (int u = 0; u < trackCount; u++)
            {
                RbbUnitTrack track = chunk.Tracks[u];
                writer.Write(track.UnitId);
                writer.Write(track.Callsign ?? string.Empty);

                byte staticFlags = (byte)(
                    (track.IsFriendlyToPlayer ? 0x01 : 0x00)
                    | (track.IsAirUnit ? 0x02 : 0x00)
                    | (((byte)track.Role & 0x3F) << 2));
                writer.Write(staticFlags);

                RbbTickPose tick0 = GetTrackTickSafe(track.Ticks, 0);
                QuantizePose(tick0, bMin, bSize,
                    out ushort prevQx, out ushort prevQz, out short prevQAlt,
                    out byte prevQHead, out byte prevQHealth, out byte prevQSupp, out byte prevDynFlags);

                writer.Write(prevQx);
                writer.Write(prevQz);
                writer.Write(prevQAlt);
                writer.Write(prevQHead);
                writer.Write(prevQHealth);
                writer.Write(prevQSupp);
                writer.Write(prevDynFlags);

                int stationaryRun = 0;

                for (int t = 1; t < tickCount; t++)
                {
                    RbbTickPose pose = GetTrackTickSafe(track.Ticks, t);
                    QuantizePose(pose, bMin, bSize,
                        out ushort qx, out ushort qz, out short qAlt,
                        out byte qHead, out byte qHealth, out byte qSupp, out byte dynFlags);

                    int dqx = qx - prevQx;
                    int dqz = qz - prevQz;

                    bool isStationary =
                        dqx == 0
                        && dqz == 0
                        && qAlt == prevQAlt
                        && qHead == prevQHead
                        && qHealth == prevQHealth
                        && qSupp == prevQSupp
                        && dynFlags == prevDynFlags;

                    if (isStationary)
                    {
                        stationaryRun++;
                        if (stationaryRun == 127)
                        {
                            writer.Write((byte)(StationaryRleBit | stationaryRun));
                            stationaryRun = 0;
                        }
                        continue;
                    }

                    if (stationaryRun > 0)
                    {
                        writer.Write((byte)(StationaryRleBit | stationaryRun));
                        stationaryRun = 0;
                    }

                    byte changeMask = 0;
                    bool smallXz = false;
                    if (dqx != 0 || dqz != 0)
                    {
                        if (dqx >= sbyte.MinValue && dqx <= sbyte.MaxValue && dqz >= sbyte.MinValue && dqz <= sbyte.MaxValue)
                        {
                            changeMask |= DeltaSmallXzBit;
                            smallXz = true;
                        }
                        else
                        {
                            changeMask |= DeltaFullXzBit;
                        }
                    }

                    if (qAlt != prevQAlt) changeMask |= DeltaAltBit;
                    if (qHead != prevQHead) changeMask |= DeltaHeadingBit;
                    if (qHealth != prevQHealth) changeMask |= DeltaHealthBit;
                    if (qSupp != prevQSupp) changeMask |= DeltaSuppressionBit;
                    if (dynFlags != prevDynFlags) changeMask |= DeltaDynFlagsBit;

                    writer.Write(changeMask);

                    if (smallXz)
                    {
                        writer.Write((sbyte)dqx);
                        writer.Write((sbyte)dqz);
                    }
                    else if ((changeMask & DeltaFullXzBit) != 0)
                    {
                        writer.Write(qx);
                        writer.Write(qz);
                    }

                    if ((changeMask & DeltaAltBit) != 0) writer.Write(qAlt);
                    if ((changeMask & DeltaHeadingBit) != 0) writer.Write(qHead);
                    if ((changeMask & DeltaHealthBit) != 0) writer.Write(qHealth);
                    if ((changeMask & DeltaSuppressionBit) != 0) writer.Write(qSupp);
                    if ((changeMask & DeltaDynFlagsBit) != 0) writer.Write(dynFlags);

                    prevQx = qx;
                    prevQz = qz;
                    prevQAlt = qAlt;
                    prevQHead = qHead;
                    prevQHealth = qHealth;
                    prevQSupp = qSupp;
                    prevDynFlags = dynFlags;
                }

                if (stationaryRun > 0)
                {
                    writer.Write((byte)(StationaryRleBit | stationaryRun));
                }
            }

            writer.Write((ushort)eventCount);
            for (int e = 0; e < eventCount; e++)
            {
                RbbCombatEvent ev = chunk.Events[e];
                writer.Write(ev.TimeSec);
                writer.Write((byte)ev.Kind);
                writer.Write((byte)ev.BallisticCategory);
                writer.Write(ev.ShooterUnitId);
                writer.Write(ev.TargetUnitId);

                byte eventFlags = (byte)(
                    (ev.IsShooterFriendlyToPlayer ? 0x01 : 0x00)
                    | (ev.IsTargetFriendlyToPlayer ? 0x02 : 0x00)
                    | (ev.WasShooterSpotted ? 0x04 : 0x00)
                    | (ev.WasTargetSpotted ? 0x08 : 0x00)
                    | (ev.HasShooterOrigin ? 0x10 : 0x00));
                writer.Write(eventFlags);

                if (ev.HasShooterOrigin)
                {
                    writer.Write(QuantizeCoord(ev.ShooterPos.X, bMin.X, bSize.X));
                    writer.Write(QuantizeCoord(ev.ShooterPos.Z, bMin.Z, bSize.Z));
                    writer.Write(QuantizeAlt(ev.ShooterAltMeters));
                }

                writer.Write(QuantizeCoord(ev.TargetPos.X, bMin.X, bSize.X));
                writer.Write(QuantizeCoord(ev.TargetPos.Z, bMin.Z, bSize.Z));
                writer.Write(QuantizeAlt(ev.TargetAltMeters));
                writer.Write(ev.DamageAmount);
            }
        }

        private static bool TryDecodeCompressedChunk(byte[] compressedPayload, out RbbKeyframeChunk chunk)
        {
            chunk = null;
            try
            {
                using (var compStream = new MemoryStream(compressedPayload, writable: false))
                using (var deflate = new DeflateStream(compStream, CompressionMode.Decompress))
                using (var rawStream = new MemoryStream(4096))
                {
                    deflate.CopyTo(rawStream);
                    rawStream.Position = 0;

                    using (var reader = new BinaryReader(rawStream, Encoding.UTF8, leaveOpen: true))
                    {
                        chunk = ReadUncompressedChunkPayload(reader);
                        return chunk != null;
                    }
                }
            }
            catch
            {
                chunk = null;
                return false;
            }
        }

        private static RbbKeyframeChunk ReadUncompressedChunkPayload(BinaryReader reader)
        {
            int chunkIndex = reader.ReadInt32();
            float startTimeSec = reader.ReadSingle();
            float tickIntervalSec = reader.ReadSingle();
            int tickCount = reader.ReadUInt16();
            if (tickCount < 1 || tickCount > MaxTicksPerChunk)
                return null;

            float bMinX = reader.ReadSingle();
            float bMinZ = reader.ReadSingle();
            float bSizeX = reader.ReadSingle();
            float bSizeZ = reader.ReadSingle();
            var bMin = new Float2(bMinX, bMinZ);
            var bSize = new Float2(bSizeX, bSizeZ);

            int trackCount = reader.ReadUInt16();
            if (trackCount > MaxTracksPerChunk)
                return null;

            var tracks = new List<RbbUnitTrack>(trackCount);
            for (int u = 0; u < trackCount; u++)
            {
                int unitId = reader.ReadInt32();
                string callsign = reader.ReadString();
                byte staticFlags = reader.ReadByte();

                bool isFriendly = (staticFlags & 0x01) != 0;
                bool isAir = (staticFlags & 0x02) != 0;
                var role = (eRbbUnitRole)((staticFlags >> 2) & 0x3F);

                var ticks = new RbbTickPose[tickCount];

                ushort qx = reader.ReadUInt16();
                ushort qz = reader.ReadUInt16();
                short qAlt = reader.ReadInt16();
                byte qHead = reader.ReadByte();
                byte qHealth = reader.ReadByte();
                byte qSupp = reader.ReadByte();
                byte dynFlags = reader.ReadByte();

                ticks[0] = DequantizePose(qx, qz, qAlt, qHead, qHealth, qSupp, dynFlags, bMin, bSize);

                int t = 1;
                while (t < tickCount)
                {
                    byte control = reader.ReadByte();
                    if ((control & StationaryRleBit) != 0)
                    {
                        int runLen = control & 0x7F;
                        if (runLen <= 0 || t + runLen > tickCount)
                            return null;

                        RbbTickPose repeated = DequantizePose(qx, qz, qAlt, qHead, qHealth, qSupp, dynFlags, bMin, bSize);
                        for (int r = 0; r < runLen; r++)
                        {
                            ticks[t++] = repeated;
                        }
                        continue;
                    }

                    if ((control & DeltaSmallXzBit) != 0)
                    {
                        int dqx = reader.ReadSByte();
                        int dqz = reader.ReadSByte();
                        qx = (ushort)ClampInt(qx + dqx, 0, ushort.MaxValue);
                        qz = (ushort)ClampInt(qz + dqz, 0, ushort.MaxValue);
                    }
                    else if ((control & DeltaFullXzBit) != 0)
                    {
                        qx = reader.ReadUInt16();
                        qz = reader.ReadUInt16();
                    }

                    if ((control & DeltaAltBit) != 0) qAlt = reader.ReadInt16();
                    if ((control & DeltaHeadingBit) != 0) qHead = reader.ReadByte();
                    if ((control & DeltaHealthBit) != 0) qHealth = reader.ReadByte();
                    if ((control & DeltaSuppressionBit) != 0) qSupp = reader.ReadByte();
                    if ((control & DeltaDynFlagsBit) != 0) dynFlags = reader.ReadByte();

                    ticks[t++] = DequantizePose(qx, qz, qAlt, qHead, qHealth, qSupp, dynFlags, bMin, bSize);
                }

                tracks.Add(new RbbUnitTrack(unitId, callsign, isFriendly, role, isAir, ticks));
            }

            int eventCount = reader.ReadUInt16();
            if (eventCount > MaxEventsPerChunk)
                return null;

            var events = new List<RbbCombatEvent>(eventCount);
            for (int e = 0; e < eventCount; e++)
            {
                float timeSec = reader.ReadSingle();
                var kind = (eRbbCombatEventKind)reader.ReadByte();
                var ballisticCat = (eRbbBallisticCategory)reader.ReadByte();
                int shooterId = reader.ReadInt32();
                int targetId = reader.ReadInt32();
                byte eventFlags = reader.ReadByte();

                bool shooterFriendly = (eventFlags & 0x01) != 0;
                bool targetFriendly = (eventFlags & 0x02) != 0;
                bool shooterSpotted = (eventFlags & 0x04) != 0;
                bool targetSpotted = (eventFlags & 0x08) != 0;
                bool hasShooterOrigin = (eventFlags & 0x10) != 0;

                Float2 shooterPos = Float2.Zero;
                float shooterAlt = 0f;
                if (hasShooterOrigin)
                {
                    ushort qsx = reader.ReadUInt16();
                    ushort qsz = reader.ReadUInt16();
                    short qsAlt = reader.ReadInt16();
                    shooterPos = new Float2(
                        DequantizeCoord(qsx, bMin.X, bSize.X),
                        DequantizeCoord(qsz, bMin.Z, bSize.Z));
                    shooterAlt = DequantizeAlt(qsAlt);
                }

                ushort qtx = reader.ReadUInt16();
                ushort qtz = reader.ReadUInt16();
                short qtAlt = reader.ReadInt16();
                float damageAmount = reader.ReadSingle();

                var targetPos = new Float2(
                    DequantizeCoord(qtx, bMin.X, bSize.X),
                    DequantizeCoord(qtz, bMin.Z, bSize.Z));
                float targetAlt = DequantizeAlt(qtAlt);

                events.Add(new RbbCombatEvent(
                    timeSec: timeSec,
                    kind: kind,
                    ballisticCategory: ballisticCat,
                    shooterUnitId: shooterId,
                    targetUnitId: targetId,
                    isShooterFriendlyToPlayer: shooterFriendly,
                    isTargetFriendlyToPlayer: targetFriendly,
                    wasShooterSpotted: shooterSpotted,
                    wasTargetSpotted: targetSpotted,
                    hasShooterOrigin: hasShooterOrigin,
                    shooterPos: shooterPos,
                    shooterAltMeters: shooterAlt,
                    targetPos: targetPos,
                    targetAltMeters: targetAlt,
                    damageAmount: damageAmount));
            }

            return new RbbKeyframeChunk(
                chunkIndex: chunkIndex,
                startTimeSec: startTimeSec,
                tickIntervalSec: tickIntervalSec,
                tickCount: tickCount,
                boundsMin: bMin,
                boundsSize: bSize,
                tracks: tracks,
                events: events);
        }

        private static RbbTickPose GetTrackTickSafe(RbbTickPose[] ticks, int index)
        {
            if (ticks == null || ticks.Length == 0)
                return new RbbTickPose(Float2.Zero, 0f, 0f, 0f, 0f, false, false, isPresent: false);
            if (index < ticks.Length)
                return ticks[index];
            return ticks[ticks.Length - 1];
        }

        private static void QuantizePose(
            RbbTickPose pose,
            Float2 bMin,
            Float2 bSize,
            out ushort qx,
            out ushort qz,
            out short qAlt,
            out byte qHead,
            out byte qHealth,
            out byte qSupp,
            out byte dynFlags)
        {
            qx = QuantizeCoord(pose.Position.X, bMin.X, bSize.X);
            qz = QuantizeCoord(pose.Position.Z, bMin.Z, bSize.Z);
            qAlt = QuantizeAlt(pose.AltitudeMeters);
            qHead = QuantizeHeading(pose.HeadingDeg);
            qHealth = QuantizeRatio(pose.HealthRatio);
            qSupp = QuantizeRatio(pose.SuppressionRatio);
            dynFlags = (byte)(
                (pose.WasSpottedByPlayerAtTick ? 0x01 : 0x00)
                | (pose.IsAlive ? 0x02 : 0x00)
                | (pose.IsPresent ? 0x04 : 0x00));
        }

        private static RbbTickPose DequantizePose(
            ushort qx,
            ushort qz,
            short qAlt,
            byte qHead,
            byte qHealth,
            byte qSupp,
            byte dynFlags,
            Float2 bMin,
            Float2 bSize)
        {
            return new RbbTickPose(
                position: new Float2(
                    DequantizeCoord(qx, bMin.X, bSize.X),
                    DequantizeCoord(qz, bMin.Z, bSize.Z)),
                altitudeMeters: DequantizeAlt(qAlt),
                headingDeg: DequantizeHeading(qHead),
                healthRatio: DequantizeRatio(qHealth),
                suppressionRatio: DequantizeRatio(qSupp),
                wasSpottedByPlayerAtTick: (dynFlags & 0x01) != 0,
                isAlive: (dynFlags & 0x02) != 0,
                isPresent: (dynFlags & 0x04) != 0);
        }

        internal static ushort QuantizeCoord(float value, float min, float size)
        {
            if (float.IsNaN(value) || size <= 0f)
                return 0;
            float norm = (value - min) / size;
            if (norm <= 0f) return 0;
            if (norm >= 1f) return ushort.MaxValue;
            return (ushort)Math.Round(norm * ushort.MaxValue);
        }

        internal static float DequantizeCoord(ushort quantized, float min, float size)
        {
            return min + (quantized / 65535f) * size;
        }

        private static short QuantizeAlt(float altMeters)
        {
            if (float.IsNaN(altMeters))
                return 0;
            float clamped = ClampFloat(altMeters, -3200f, 3200f);
            return (short)Math.Round(clamped * 10f);
        }

        private static float DequantizeAlt(short qAlt)
        {
            return qAlt * 0.1f;
        }

        private static byte QuantizeHeading(float headingDeg)
        {
            if (float.IsNaN(headingDeg) || float.IsInfinity(headingDeg))
                return 0;
            float norm = headingDeg % 360f;
            if (norm < 0f) norm += 360f;
            return (byte)((int)Math.Round((norm / 360f) * 256f) & 0xFF);
        }

        private static float DequantizeHeading(byte qHeading)
        {
            return qHeading * (360f / 256f);
        }

        private static byte QuantizeRatio(float ratio)
        {
            if (float.IsNaN(ratio) || ratio <= 0f)
                return 0;
            if (ratio >= 1f)
                return byte.MaxValue;
            return (byte)Math.Round(ratio * 255f);
        }

        private static float DequantizeRatio(byte qRatio)
        {
            return qRatio / 255f;
        }

        private static int ClampInt(int v, int min, int max)
        {
            if (v < min) return min;
            if (v > max) return max;
            return v;
        }

        private static float ClampFloat(float v, float min, float max)
        {
            if (v < min) return min;
            if (v > max) return max;
            return v;
        }

        private static int ReadExact(Stream stream, byte[] buffer, int offset, int count)
        {
            int total = 0;
            while (total < count)
            {
                int read = stream.Read(buffer, offset + total, count - total);
                if (read <= 0)
                    break;
                total += read;
            }
            return total;
        }

        private static void WriteInt32LittleEndian(byte[] buf, int offset, int value)
        {
            WriteUInt32LittleEndian(buf, offset, unchecked((uint)value));
        }

        private static void WriteUInt32LittleEndian(byte[] buf, int offset, uint value)
        {
            buf[offset] = (byte)(value & 0xFF);
            buf[offset + 1] = (byte)((value >> 8) & 0xFF);
            buf[offset + 2] = (byte)((value >> 16) & 0xFF);
            buf[offset + 3] = (byte)((value >> 24) & 0xFF);
        }

        private static int ReadInt32LittleEndian(byte[] buf, int offset)
        {
            return unchecked((int)ReadUInt32LittleEndian(buf, offset));
        }

        private static uint ReadUInt32LittleEndian(byte[] buf, int offset)
        {
            return (uint)(buf[offset]
                | (buf[offset + 1] << 8)
                | (buf[offset + 2] << 16)
                | (buf[offset + 3] << 24));
        }

        internal static uint ComputeCrc32(byte[] data, int offset, int count)
        {
            uint crc = 0xFFFFFFFFu;
            int end = offset + count;
            for (int i = offset; i < end; i++)
            {
                byte idx = (byte)((crc ^ data[i]) & 0xFFu);
                crc = (crc >> 8) ^ Crc32Table[idx];
            }
            return crc ^ 0xFFFFFFFFu;
        }

        private static uint[] BuildCrc32Table()
        {
            var table = new uint[256];
            const uint poly = 0xEDB88320u;
            for (uint i = 0; i < 256; i++)
            {
                uint c = i;
                for (int bit = 0; bit < 8; bit++)
                {
                    c = ((c & 1u) != 0) ? (poly ^ (c >> 1)) : (c >> 1);
                }
                table[i] = c;
            }
            return table;
        }
    }

    /// <summary>
    /// Time-indexed replay sampler with strict Fog-of-War fairness filtering (Review Focus #2).
    /// When <c>revealUnspottedEnemies == false</c> (mid-battle F7 pause inspection), strips all enemy tracks
    /// that were unspotted at the sampled tick, strips blind impacts on unspotted enemy targets, and masks
    /// shooter origin coordinates/IDs whenever the shooter was unspotted.
    /// </summary>
    internal static class RbbReplayQuery
    {
        public const float DefaultEventTrailWindowSec = 5.0f;

        public static RbbFrameSnapshot SampleFrameAt(
            IReadOnlyList<RbbKeyframeChunk> chunks,
            float timeSec,
            bool revealUnspottedEnemies)
        {
            return SampleFrameAt(chunks, timeSec, revealUnspottedEnemies, DefaultEventTrailWindowSec);
        }

        public static RbbFrameSnapshot SampleFrameAt(
            IReadOnlyList<RbbKeyframeChunk> chunks,
            float timeSec,
            bool revealUnspottedEnemies,
            float eventTrailWindowSec)
        {
            if (chunks == null || chunks.Count == 0)
            {
                float safeTime = float.IsNaN(timeSec) || float.IsInfinity(timeSec) ? 0f : Math.Max(0f, timeSec);
                return new RbbFrameSnapshot(safeTime, revealUnspottedEnemies, Array.Empty<RbbUnitPoseSnapshot>(), Array.Empty<RbbCombatEvent>());
            }

            GetTimelineBounds(chunks, out float minTimeSec, out float maxTimeSec);
            float clampedTime = float.IsNaN(timeSec) ? minTimeSec : Math.Max(minTimeSec, Math.Min(maxTimeSec, timeSec));
            float windowSec = float.IsNaN(eventTrailWindowSec) || eventTrailWindowSec < 0f
                ? DefaultEventTrailWindowSec
                : eventTrailWindowSec;

            RbbKeyframeChunk activeChunk = FindChunkAtTime(chunks, clampedTime);
            var units = new List<RbbUnitPoseSnapshot>(activeChunk.Tracks.Count);

            float exactTick = (clampedTime - activeChunk.StartTimeSec) / activeChunk.TickIntervalSec;
            if (exactTick < 0f) exactTick = 0f;
            float maxTickIndex = Math.Max(0, activeChunk.TickCount - 1);
            if (exactTick > maxTickIndex) exactTick = maxTickIndex;

            int tickA = (int)Math.Floor(exactTick);
            int tickB = Math.Min(activeChunk.TickCount - 1, tickA + 1);
            float lerpT = exactTick - tickA;

            for (int i = 0; i < activeChunk.Tracks.Count; i++)
            {
                RbbUnitTrack track = activeChunk.Tracks[i];
                if (track.Ticks == null || track.Ticks.Length == 0)
                    continue;

                RbbTickPose poseA = track.Ticks[Math.Min(tickA, track.Ticks.Length - 1)];
                RbbTickPose poseB = track.Ticks[Math.Min(tickB, track.Ticks.Length - 1)];

                if (!poseA.IsPresent && !poseB.IsPresent)
                    continue;

                bool isFriendly = track.IsFriendlyToPlayer;
                RbbTickPose sampled;

                if (!revealUnspottedEnemies && !isFriendly)
                {
                    bool spottedA = poseA.IsPresent && poseA.WasSpottedByPlayerAtTick;
                    bool spottedB = poseB.IsPresent && poseB.WasSpottedByPlayerAtTick;

                    if (!spottedA && !spottedB)
                        continue; // Strip unspotted enemy track completely

                    if (spottedA && spottedB)
                    {
                        sampled = InterpolatePose(poseA, poseB, lerpT);
                    }
                    else if (spottedA)
                    {
                        if (lerpT >= 0.5f)
                            continue; // Went dark into FoW; never leak unspotted destination
                        sampled = poseA;
                    }
                    else
                    {
                        if (lerpT < 0.5f)
                            continue; // Not yet spotted; never leak unspotted origin
                        sampled = poseB;
                    }
                }
                else
                {
                    if (poseA.IsPresent && poseB.IsPresent)
                        sampled = InterpolatePose(poseA, poseB, lerpT);
                    else
                        sampled = poseA.IsPresent ? poseA : poseB;
                }

                units.Add(new RbbUnitPoseSnapshot(
                    unitId: track.UnitId,
                    callsign: track.Callsign,
                    isFriendlyToPlayer: isFriendly,
                    role: track.Role,
                    isAirUnit: track.IsAirUnit,
                    position: sampled.Position,
                    altitudeMeters: sampled.AltitudeMeters,
                    headingDeg: sampled.HeadingDeg,
                    healthRatio: sampled.HealthRatio,
                    suppressionRatio: sampled.SuppressionRatio,
                    wasSpottedByPlayerAtTick: isFriendly || sampled.WasSpottedByPlayerAtTick,
                    isAlive: sampled.IsAlive));
            }

            float minEventTime = clampedTime - windowSec - 1e-4f;
            float maxEventTime = clampedTime + 1e-4f;
            var events = new List<RbbCombatEvent>();

            for (int c = 0; c < chunks.Count; c++)
            {
                RbbKeyframeChunk chunk = chunks[c];
                if (chunk.EndTimeSec < minEventTime || chunk.StartTimeSec > maxEventTime + chunk.TickIntervalSec)
                    continue;

                for (int e = 0; e < chunk.Events.Count; e++)
                {
                    RbbCombatEvent ev = chunk.Events[e];
                    if (ev.TimeSec < minEventTime || ev.TimeSec > maxEventTime)
                        continue;

                    if (TryFilterCombatEvent(ev, revealUnspottedEnemies, out RbbCombatEvent filtered))
                    {
                        events.Add(filtered);
                    }
                }
            }

            return new RbbFrameSnapshot(clampedTime, revealUnspottedEnemies, units, events);
        }

        public static List<RbbCombatEvent> CollectAllEvents(
            IReadOnlyList<RbbKeyframeChunk> chunks,
            bool revealUnspottedEnemies)
        {
            var result = new List<RbbCombatEvent>();
            if (chunks == null)
                return result;

            for (int c = 0; c < chunks.Count; c++)
            {
                IReadOnlyList<RbbCombatEvent> chunkEvents = chunks[c].Events;
                for (int e = 0; e < chunkEvents.Count; e++)
                {
                    if (TryFilterCombatEvent(chunkEvents[e], revealUnspottedEnemies, out RbbCombatEvent filtered))
                    {
                        result.Add(filtered);
                    }
                }
            }

            return result;
        }

        public static void GetTimelineBounds(
            IReadOnlyList<RbbKeyframeChunk> chunks,
            out float startTimeSec,
            out float endTimeSec)
        {
            if (chunks == null || chunks.Count == 0)
            {
                startTimeSec = 0f;
                endTimeSec = 0f;
                return;
            }

            startTimeSec = chunks[0].StartTimeSec;
            endTimeSec = chunks[0].EndTimeSec;
            for (int i = 1; i < chunks.Count; i++)
            {
                if (chunks[i].StartTimeSec < startTimeSec)
                    startTimeSec = chunks[i].StartTimeSec;
                if (chunks[i].EndTimeSec > endTimeSec)
                    endTimeSec = chunks[i].EndTimeSec;
            }
        }

        private static bool TryFilterCombatEvent(
            RbbCombatEvent ev,
            bool revealUnspottedEnemies,
            out RbbCombatEvent filtered)
        {
            if (revealUnspottedEnemies)
            {
                filtered = ev;
                return true;
            }

            // Mid-battle FoW: strip impacts on unspotted enemy targets so blind fire cannot confirm hidden hits
            if (!ev.IsTargetFriendlyToPlayer && !ev.WasTargetSpotted)
            {
                filtered = default;
                return false;
            }

            // Mid-battle FoW: strip enemy shooter origin & ID whenever shooter was unspotted
            if (!ev.IsShooterFriendlyToPlayer && !ev.WasShooterSpotted)
            {
                filtered = ev.WithMaskedShooterOrigin();
                return true;
            }

            filtered = ev;
            return true;
        }

        private static RbbKeyframeChunk FindChunkAtTime(IReadOnlyList<RbbKeyframeChunk> chunks, float timeSec)
        {
            int lo = 0;
            int hi = chunks.Count - 1;
            while (lo <= hi)
            {
                int mid = lo + ((hi - lo) >> 1);
                RbbKeyframeChunk candidate = chunks[mid];
                if (timeSec < candidate.StartTimeSec)
                {
                    hi = mid - 1;
                }
                else if (timeSec >= candidate.EndTimeSec && mid < chunks.Count - 1)
                {
                    lo = mid + 1;
                }
                else
                {
                    return candidate;
                }
            }

            int clampedIdx = Math.Max(0, Math.Min(chunks.Count - 1, lo));
            return chunks[clampedIdx];
        }

        private static RbbTickPose InterpolatePose(RbbTickPose a, RbbTickPose b, float t)
        {
            if (t <= 1e-5f) return a;
            if (t >= 1f - 1e-5f) return b;

            Float2 pos = a.Position + (b.Position - a.Position) * t;
            float alt = a.AltitudeMeters + (b.AltitudeMeters - a.AltitudeMeters) * t;
            float head = LerpAngleDeg(a.HeadingDeg, b.HeadingDeg, t);
            float health = a.HealthRatio + (b.HealthRatio - a.HealthRatio) * t;
            float supp = a.SuppressionRatio + (b.SuppressionRatio - a.SuppressionRatio) * t;
            bool spotted = t < 0.5f ? a.WasSpottedByPlayerAtTick : b.WasSpottedByPlayerAtTick;
            bool alive = t < 0.5f ? a.IsAlive : b.IsAlive;

            return new RbbTickPose(pos, alt, head, health, supp, spotted, alive, isPresent: true);
        }

        private static float LerpAngleDeg(float a, float b, float t)
        {
            float delta = (b - a) % 360f;
            if (delta > 180f) delta -= 360f;
            if (delta < -180f) delta += 360f;
            float result = (a + delta * t) % 360f;
            if (result < 0f) result += 360f;
            return result;
        }
    }

    internal enum eRecorderUpdateAction : byte
    {
        CloseLeftScene = 0,
        HoldEndedOrUnloading = 1,
        StartNewSession = 2,
        HoldPausedOrTacView = 3,
        SampleActiveBattle = 4
    }

    internal enum eEnterTacViewDecision : byte
    {
        IgnoreNotReady = 0,
        AlreadyActiveNoOp = 1,
        AlreadyActiveStartNewsreel = 2,
        EnterFresh = 3
    }

    /// <summary>
    /// Pure System.* session-lifecycle, re-entrancy, and end-of-battle UI visibility guards shared by
    /// <c>BattleRecorderService</c>, <c>TacViewScrubberUI</c>, and headless <c>RegimentsModSuite.Tests</c>.
    /// </summary>
    internal static class BlackBoxLifecycleGuards
    {
        /// <summary>
        /// Evaluates <c>BattleRecorderService.Update()</c> transitions.
        /// Checks <paramref name="isEndOfSession"/> and <paramref name="isMapUnloading"/> BEFORE
        /// <c>!isSessionRecording</c> so Operations phase-end (<c>GameController.UnloadSession</c> ->
        /// <c>PostPhaseMenu.Show</c> while <c>isInScene</c> remains true) never clears <c>_flushedChunks</c>
        /// or opens a spurious 0.0s .rbb file.
        /// </summary>
        public static eRecorderUpdateAction EvaluateRecorderUpdateLifecycle(
            bool isInScene,
            bool isSceneSetupDone,
            bool isEndOfSession,
            bool isMapUnloading,
            bool isSessionRecording,
            bool isPaused,
            bool isTacViewActive)
        {
            if (!isInScene || !isSceneSetupDone)
                return eRecorderUpdateAction.CloseLeftScene;

            if (isEndOfSession || isMapUnloading)
                return eRecorderUpdateAction.HoldEndedOrUnloading;

            if (!isSessionRecording)
                return eRecorderUpdateAction.StartNewSession;

            if (isPaused || isTacViewActive)
                return eRecorderUpdateAction.HoldPausedOrTacView;

            return eRecorderUpdateAction.SampleActiveBattle;
        }

        /// <summary>
        /// Guards <c>TacViewScrubberUI.EnterTacView(bool)</c> against re-entrancy when TacView is already open
        /// so clicking an end-of-battle button or re-triggering entry never clobbers <c>_savedCamera</c> or
        /// <c>_hidPostBattleFadeGroup</c> / <c>_hidPostPhaseFadeGroup</c>.
        /// </summary>
        public static eEnterTacViewDecision EvaluateEnterTacViewRequest(
            bool isInScene,
            bool isSceneSetupDone,
            bool hasRecorder,
            bool isTacViewActive,
            bool isNewsreelActive,
            bool startNewsreel)
        {
            if (isTacViewActive)
            {
                return (startNewsreel && !isNewsreelActive)
                    ? eEnterTacViewDecision.AlreadyActiveStartNewsreel
                    : eEnterTacViewDecision.AlreadyActiveNoOp;
            }

            if (!isInScene || !isSceneSetupDone || !hasRecorder)
                return eEnterTacViewDecision.IgnoreNotReady;

            return eEnterTacViewDecision.EnterFresh;
        }

        /// <summary>
        /// Determines whether an injected uGUI <c>[INSPECT 3D TACVIEW (F7)]</c> button should be active.
        /// Hides whenever TacView is open, HUD is hidden via <c>I</c> key, battle has not ended, or the
        /// owning <c>PostBattleStats</c> / <c>PostPhaseMenu</c> <c>FadeGroup</c> is hidden.
        /// </summary>
        public static bool ShouldShowInjectedEndOfBattleButton(
            bool isInScene,
            bool isEndOfSession,
            bool isTacViewActive,
            bool isHudHidden,
            bool isParentPanelVisible)
        {
            return isInScene
                && isEndOfSession
                && !isTacViewActive
                && !isHudHidden
                && isParentPanelVisible;
        }
    }
}
