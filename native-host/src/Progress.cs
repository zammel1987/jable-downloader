using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace JableDownload.NativeHost
{
    internal sealed class DownloadProgress
    {
        public DownloadProgress(string phase, int percent)
        {
            Phase = phase;
            Percent = percent;
        }

        public string Phase { get; private set; }
        public int Percent { get; private set; }
    }

    internal sealed class DownloaderProgressParser
    {
        private const int MaximumBufferCharacters = 4096;
        private const int MaximumTrackPrefixCharacters = 384;
        private static readonly Regex ProgressPattern = new Regex(
            "(?<track>Vid|Aud|Sub)\\s(?<descriptor>(?:(?!(?:Vid|Aud|Sub)\\s).){0,"
                + MaximumTrackPrefixCharacters.ToString(CultureInfo.InvariantCulture)
                + "}?)(?<current>[0-9]+(?:[.,][0-9]+)?)/(?<total>[0-9]+(?:[.,][0-9]+)?)\\s+"
                + "(?<percent>[0-9]{1,3}(?:[.,][0-9]{1,2})?)%",
            RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.Singleline);
        private static readonly Regex ProgressBarCharacters = new Regex(
            "[\\u2500-\\u259f]+",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);
        private static readonly Regex WhitespaceCharacters = new Regex(
            "\\s+",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private readonly StringBuilder buffer = new StringBuilder();
        private readonly Dictionary<string, double> currentFrame =
            new Dictionary<string, double>(StringComparer.Ordinal);
        private readonly Dictionary<string, int> currentFrameOccurrences =
            new Dictionary<string, int>(StringComparer.Ordinal);
        private HashSet<string> expectedFrameKeys;
        private string nonVideoFrameStartKey;
        private bool videoFrameMode;
        private string lastPhase;
        private int lastPercent = -1;

        internal int BufferedCharacterCount
        {
            get { return buffer.Length; }
        }

        public bool TryRead(string chunk, out DownloadProgress progress)
        {
            progress = null;
            if (string.IsNullOrEmpty(chunk))
            {
                return false;
            }

            buffer.Append(chunk);
            string text = buffer.ToString();
            bool sawDownloadMarker = text.IndexOf("Start downloading", StringComparison.OrdinalIgnoreCase) >= 0;
            bool sawMergeMarker = ContainsMergeMarker(text);
            int consumedCharacters = 0;
            int completedFramePercent = -1;

            MatchCollection matches = ProgressPattern.Matches(text);
            foreach (Match match in matches)
            {
                consumedCharacters = Math.Max(consumedCharacters, match.Index + match.Length);
                double current;
                double total;
                double percent;
                if (!TryReadNumber(match.Groups["current"].Value, out current)
                    || !TryReadNumber(match.Groups["total"].Value, out total)
                    || !TryReadNumber(match.Groups["percent"].Value, out percent)
                    || total <= 0
                    || current < 0
                    || current > total
                    || percent < 0
                    || percent > 100
                    || Math.Abs(percent - current / total * 100) > 1.0)
                {
                    continue;
                }

                string trackType = match.Groups["track"].Value;
                string trackKey = CreateTrackKey(trackType, match.Groups["descriptor"].Value);
                int framePercent;
                if (BeginFrameIfNeeded(trackType, trackKey, out framePercent))
                {
                    completedFramePercent = framePercent;
                }
                AddTrackToCurrentFrame(trackKey, percent);
                if (TryCompleteKnownFrame(out framePercent))
                {
                    completedFramePercent = framePercent;
                }
            }

            if (consumedCharacters > 0)
            {
                buffer.Remove(0, consumedCharacters);
            }
            TrimBuffer();

            string phase = lastPhase;
            int percentValue = lastPercent;
            if (lastPhase == "merging")
            {
                phase = "merging";
                percentValue = 99;
            }
            else if (completedFramePercent >= 0)
            {
                phase = "downloading";
                percentValue = completedFramePercent;
            }
            else if (sawDownloadMarker && phase == null)
            {
                phase = "downloading";
                percentValue = Math.Max(percentValue, 0);
            }

            if (sawMergeMarker)
            {
                phase = "merging";
                percentValue = 99;
            }

            if (phase == null)
            {
                return false;
            }
            percentValue = Math.Max(lastPercent, Math.Min(99, percentValue));
            if (phase == lastPhase && percentValue == lastPercent)
            {
                return false;
            }

            lastPhase = phase;
            lastPercent = percentValue;
            progress = new DownloadProgress(phase, percentValue);
            return true;
        }

        private bool BeginFrameIfNeeded(string trackType, string trackKey, out int percent)
        {
            percent = -1;
            if (trackType == "Vid")
            {
                if (!videoFrameMode)
                {
                    // --auto-select creates at most one video task and places it first.
                    // Discard a partial audio/subtitle tail if attachment began mid-frame.
                    videoFrameMode = true;
                    ClearCurrentFrame();
                }
                else if (currentFrame.Count > 0)
                {
                    bool completed = TryCompleteCurrentFrame(true, out percent);
                    ClearCurrentFrame();
                    return completed;
                }
                return false;
            }

            if (videoFrameMode)
            {
                return false;
            }
            if (currentFrame.Count == 0)
            {
                nonVideoFrameStartKey = trackKey;
                return false;
            }
            if (string.Equals(nonVideoFrameStartKey, trackKey, StringComparison.Ordinal))
            {
                bool completed = TryCompleteCurrentFrame(true, out percent);
                ClearCurrentFrame();
                nonVideoFrameStartKey = trackKey;
                return completed;
            }
            return false;
        }

        private void AddTrackToCurrentFrame(string baseKey, double percent)
        {
            int occurrence;
            if (!currentFrameOccurrences.TryGetValue(baseKey, out occurrence))
            {
                occurrence = 0;
            }
            occurrence += 1;
            currentFrameOccurrences[baseKey] = occurrence;
            string key = occurrence == 1
                ? baseKey
                : baseKey + "#" + occurrence.ToString(CultureInfo.InvariantCulture);
            currentFrame[key] = percent;
        }

        private bool TryCompleteKnownFrame(out int percent)
        {
            percent = -1;
            if (expectedFrameKeys == null || currentFrame.Count != expectedFrameKeys.Count)
            {
                return false;
            }
            foreach (string key in expectedFrameKeys)
            {
                if (!currentFrame.ContainsKey(key))
                {
                    return false;
                }
            }
            bool completed = TryCompleteCurrentFrame(false, out percent);
            ClearCurrentFrame();
            return completed;
        }

        private bool TryCompleteCurrentFrame(bool allowLearning, out int percent)
        {
            percent = -1;
            if (currentFrame.Count == 0)
            {
                return false;
            }
            if (expectedFrameKeys == null)
            {
                if (!allowLearning)
                {
                    return false;
                }
                expectedFrameKeys = new HashSet<string>(currentFrame.Keys, StringComparer.Ordinal);
            }
            else
            {
                if (currentFrame.Count != expectedFrameKeys.Count)
                {
                    return false;
                }
                foreach (string key in expectedFrameKeys)
                {
                    if (!currentFrame.ContainsKey(key))
                    {
                        return false;
                    }
                }
            }

            double total = 0;
            foreach (double value in currentFrame.Values)
            {
                total += value;
            }
            percent = Math.Min(99, (int)Math.Floor(total / currentFrame.Count));
            return true;
        }

        private void ClearCurrentFrame()
        {
            currentFrame.Clear();
            currentFrameOccurrences.Clear();
        }

        private static string CreateTrackKey(string trackType, string descriptor)
        {
            string normalized = ProgressBarCharacters.Replace(descriptor ?? string.Empty, " ");
            normalized = WhitespaceCharacters.Replace(normalized, " ").Trim();
            return trackType + ":" + normalized;
        }

        private static bool ContainsMergeMarker(string value)
        {
            return value.IndexOf("Muxing to ", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static bool TryReadNumber(string value, out double result)
        {
            return double.TryParse(
                value.Replace(',', '.'),
                NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture,
                out result);
        }

        private void TrimBuffer()
        {
            if (buffer.Length > MaximumBufferCharacters)
            {
                buffer.Remove(0, buffer.Length - MaximumBufferCharacters);
            }
        }
    }

    internal sealed class DownloadProgressEmitter
    {
        private readonly object syncRoot = new object();
        private readonly DownloaderProgressParser parser = new DownloaderProgressParser();
        private readonly Action<DownloadProgress> emit;
        private bool stopped;

        public DownloadProgressEmitter(Action<DownloadProgress> emit)
        {
            if (emit == null)
            {
                throw new ArgumentNullException("emit");
            }
            this.emit = emit;
        }

        public void Feed(string chunk)
        {
            lock (syncRoot)
            {
                if (stopped)
                {
                    return;
                }
                try
                {
                    DownloadProgress progress;
                    if (parser.TryRead(chunk, out progress))
                    {
                        emit(progress);
                    }
                }
                catch
                {
                    // Progress is best-effort and must never terminate the download.
                }
            }
        }

        public void Stop()
        {
            lock (syncRoot)
            {
                stopped = true;
            }
        }
    }
}
