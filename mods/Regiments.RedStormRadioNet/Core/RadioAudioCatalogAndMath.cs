using System;
using System.Collections.Generic;
using System.IO;

namespace Regiments.RedStormRadioNet
{
    internal enum eRadioPackAudioFormat
    {
        OggVorbis = 0,
        Wav = 1
    }

    internal readonly struct VoiceClipEntry
    {
        public string RelativeKey { get; }
        public string FullPath { get; }
        public string FileUri { get; }
        public eRadioPackAudioFormat Format { get; }

        public VoiceClipEntry(string relativeKey, string fullPath, string fileUri, eRadioPackAudioFormat format)
        {
            RelativeKey = relativeKey ?? string.Empty;
            FullPath = fullPath ?? string.Empty;
            FileUri = fileUri ?? string.Empty;
            Format = format;
        }
    }

    /// <summary>
    /// Pure System.* startup-indexed O(1) RAM dictionary of external .ogg/.wav voice pack stems under
    /// BepInEx/plugins/RedStormRadioNet/packs/. Zero File.Exists calls during combat or rendering (Review Focus #3).
    /// </summary>
    internal sealed class VoicePackCatalog
    {
        private static readonly string[] KnownFactionPrefixes =
        {
            "ussr_", "csla_", "frg_", "gdr_", "bel_", "fra_", "pol_", "can_", "nld_", "us_", "uk_", "tf_"
        };

        private readonly Dictionary<string, List<VoiceClipEntry>> _clipsByKey =
            new Dictionary<string, List<VoiceClipEntry>>(StringComparer.OrdinalIgnoreCase);

        private readonly Dictionary<string, int> _roundRobinCursor =
            new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        public int TotalClipFiles { get; private set; }
        public int DistinctKeyCount => _clipsByKey.Count;
        public bool HasAnyClips => TotalClipFiles > 0;

        public void Clear()
        {
            _clipsByKey.Clear();
            _roundRobinCursor.Clear();
            TotalClipFiles = 0;
        }

        public int IndexDirectory(string packsRootDir)
        {
            Clear();

            if (string.IsNullOrWhiteSpace(packsRootDir))
                return 0;

            DirectoryInfo rootInfo;
            try
            {
                rootInfo = new DirectoryInfo(packsRootDir);
                if (!rootInfo.Exists)
                    return 0;
            }
            catch
            {
                return 0;
            }

            FileInfo[] allFiles;
            try
            {
                allFiles = rootInfo.GetFiles("*.*", SearchOption.AllDirectories);
            }
            catch
            {
                return 0;
            }

            Array.Sort(allFiles, (a, b) => string.CompareOrdinal(a.FullName, b.FullName));

            string baseFull = Path.GetFullPath(packsRootDir)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                + Path.DirectorySeparatorChar;

            for (int i = 0; i < allFiles.Length; i++)
            {
                FileInfo fi = allFiles[i];
                string ext = fi.Extension;
                eRadioPackAudioFormat format;
                if (string.Equals(ext, ".ogg", StringComparison.OrdinalIgnoreCase))
                    format = eRadioPackAudioFormat.OggVorbis;
                else if (string.Equals(ext, ".wav", StringComparison.OrdinalIgnoreCase))
                    format = eRadioPackAudioFormat.Wav;
                else
                    continue;

                string full = Path.GetFullPath(fi.FullName);
                if (!full.StartsWith(baseFull, StringComparison.OrdinalIgnoreCase))
                    continue;

                string relPath = full.Substring(baseFull.Length);
                string uri;
                try
                {
                    uri = new Uri(full).AbsoluteUri;
                }
                catch
                {
                    continue;
                }

                RegisterClipPath(relPath, full, uri, format);
                TotalClipFiles++;
            }

            return TotalClipFiles;
        }

        internal void RegisterClipPath(string relativePath, string fullPath, string fileUri, eRadioPackAudioFormat format)
        {
            if (string.IsNullOrWhiteSpace(relativePath))
                return;

            string norm = relativePath.Replace('\\', '/').Trim('/');
            int dot = norm.LastIndexOf('.');
            if (dot > 0)
                norm = norm.Substring(0, dot);

            norm = norm.Trim().ToLowerInvariant();
            if (norm.Length == 0)
                return;

            // Support optional pack-name subfolder (e.g., packs/breeze_v1/us/contact_calm_01.ogg -> us/contact_calm_01)
            norm = NormalizeLeadingPackSubfolder(norm);

            // Support flat filename layout (e.g., packs/us_contact_calm_01.ogg -> us/contact_calm_01)
            if (norm.IndexOf('/') < 0)
            {
                for (int p = 0; p < KnownFactionPrefixes.Length; p++)
                {
                    string prefix = KnownFactionPrefixes[p];
                    if (norm.StartsWith(prefix, StringComparison.Ordinal) && norm.Length > prefix.Length)
                    {
                        string tag = prefix.Substring(0, prefix.Length - 1);
                        norm = tag + "/" + norm.Substring(prefix.Length);
                        break;
                    }
                }
            }

            var entry = new VoiceClipEntry(norm, fullPath, fileUri, format);
            AddUnderKey(norm, entry);

            string strippedTakeKey = StripTrailingTakeNumber(norm);
            if (!string.Equals(strippedTakeKey, norm, StringComparison.Ordinal))
            {
                AddUnderKey(strippedTakeKey, entry);
            }
        }

        public bool TryResolveClip(string voicePackKey, out VoiceClipEntry clip)
        {
            clip = default;
            if (TotalClipFiles == 0 || string.IsNullOrWhiteSpace(voicePackKey))
                return false;

            string cleanKey = voicePackKey.Trim().Replace('\\', '/').ToLowerInvariant();
            if (TryPickFromKey(cleanKey, out clip))
                return true;

            // Fallback to stress-agnostic key (e.g. "us/contact_high" -> "us/contact")
            int lastSlash = cleanKey.LastIndexOf('/');
            int lastUnderscore = cleanKey.LastIndexOf('_');
            if (lastUnderscore > lastSlash + 1)
            {
                string baseEventKey = cleanKey.Substring(0, lastUnderscore);
                if (TryPickFromKey(baseEventKey, out clip))
                    return true;
            }

            return false;
        }

        private bool TryPickFromKey(string key, out VoiceClipEntry clip)
        {
            if (_clipsByKey.TryGetValue(key, out List<VoiceClipEntry> list) && list.Count > 0)
            {
                _roundRobinCursor.TryGetValue(key, out int idx);
                int chosen = ((idx % list.Count) + list.Count) % list.Count;
                _roundRobinCursor[key] = chosen + 1;
                clip = list[chosen];
                return true;
            }

            clip = default;
            return false;
        }

        private void AddUnderKey(string key, VoiceClipEntry entry)
        {
            if (!_clipsByKey.TryGetValue(key, out List<VoiceClipEntry> bucket))
            {
                bucket = new List<VoiceClipEntry>(4);
                _clipsByKey[key] = bucket;
            }
            bucket.Add(entry);
        }

        private static string NormalizeLeadingPackSubfolder(string key)
        {
            int firstSlash = key.IndexOf('/');
            if (firstSlash <= 0)
                return key;

            string rest = key.Substring(firstSlash + 1);
            int secondSlash = rest.IndexOf('/');
            if (secondSlash <= 0)
                return key;

            string candidateFaction = rest.Substring(0, secondSlash) + "_";
            for (int i = 0; i < KnownFactionPrefixes.Length; i++)
            {
                if (string.Equals(candidateFaction, KnownFactionPrefixes[i], StringComparison.Ordinal))
                    return rest;
            }
            return key;
        }

        internal static string StripTrailingTakeNumber(string key)
        {
            if (string.IsNullOrEmpty(key))
                return string.Empty;

            int end = key.Length - 1;
            while (end >= 0 && char.IsDigit(key[end]))
                end--;

            if (end < key.Length - 1 && end > 1 && (key[end] == '_' || key[end] == '-'))
            {
                string prefix = key.Substring(0, end);
                if (prefix.EndsWith("_take", StringComparison.Ordinal))
                    prefix = prefix.Substring(0, prefix.Length - 5);
                else if (prefix.EndsWith("-take", StringComparison.Ordinal))
                    prefix = prefix.Substring(0, prefix.Length - 5);

                if (prefix.Length > 0 && prefix[prefix.Length - 1] != '/')
                    return prefix;
            }

            return key;
        }
    }

    /// <summary>
    /// Pure System.* math helpers for Regiments AudioSettings slider mapping, mixer dB offsets,
    /// world-space stereo pan clamping, and 8-sector compass bearings.
    /// </summary>
    internal static class RadioVolumeMath
    {
        public const float RegimentsSilenceSliderFloor = 0.1001f;
        public const float CrossfadeDurationSec = 0.026f;
        public const float MaxStereoPan = 0.10f;

        /// <summary>
        /// Maps a Regiments AudioSettings slider [0.0 .. 2.0] to linear audibility.
        /// In AudioVolumeManager.AudioLevelToDB(level, 0.1f, 1.0f, 2.0f), any slider &lt;= 0.1f maps to 0.0001 (-80 dB silent).
        /// </summary>
        public static float SliderToLinearAudibility(float sliderValue)
        {
            if (float.IsNaN(sliderValue) || float.IsInfinity(sliderValue) || sliderValue <= RegimentsSilenceSliderFloor)
                return 0f;

            if (sliderValue <= 1.0f)
                return (sliderValue - 0.1f) / 0.9f;

            return 1.0f + Math.Min(1.5f, sliderValue - 1.0f);
        }

        public static float ComputeEffectiveVoiceVolume(float masterSlider, float voiceSlider, float modGain)
        {
            if (float.IsNaN(modGain) || float.IsInfinity(modGain) || modGain <= 0f)
                return 0f;

            float masterLin = SliderToLinearAudibility(masterSlider);
            float voiceLin = SliderToLinearAudibility(voiceSlider);
            if (masterLin <= 0f || voiceLin <= 0f)
                return 0f;

            float clampedModGain = modGain > 2.5f ? 2.5f : modGain;
            return masterLin * voiceLin * clampedModGain;
        }

        public static float GainMultiplierToDbOffset(float linearGain)
        {
            if (float.IsNaN(linearGain) || linearGain <= 0.0001f)
                return -80f;
            if (linearGain >= 0.9999f && linearGain <= 1.0001f)
                return 0f;

            return 20.0f * (float)Math.Log10(linearGain);
        }

        public static float ClampSubtleStereoPan(float normalizedScreenOffset)
        {
            if (float.IsNaN(normalizedScreenOffset) || float.IsInfinity(normalizedScreenOffset))
                return 0f;
            if (normalizedScreenOffset > MaxStereoPan)
                return MaxStereoPan;
            if (normalizedScreenOffset < -MaxStereoPan)
                return -MaxStereoPan;
            return normalizedScreenOffset;
        }

        public static string ComputeCardinalBearing(float fromX, float fromZ, float toX, float toZ)
        {
            float dx = toX - fromX;
            float dz = toZ - fromZ;
            float distSq = dx * dx + dz * dz;
            if (float.IsNaN(distSq) || distSq < 4.0f)
                return string.Empty;

            double angleDeg = Math.Atan2(dx, dz) * (180.0 / Math.PI);
            if (angleDeg < 0.0)
                angleDeg += 360.0;

            int sector = (int)Math.Floor((angleDeg + 22.5) / 45.0) & 7;
            switch (sector)
            {
                case 0: return "NORTH";
                case 1: return "NORTH-EAST";
                case 2: return "EAST";
                case 3: return "SOUTH-EAST";
                case 4: return "SOUTH";
                case 5: return "SOUTH-WEST";
                case 6: return "WEST";
                default: return "NORTH-WEST";
            }
        }
    }
}
