using System;
using System.Globalization;
using System.IO;
using System.Text;

namespace CS2MCP
{
    /// <summary>
    /// Small sidecar marker written before a build mutates the ledger and
    /// removed only after the terminal ledger save succeeds. A leftover marker
    /// makes the next load fail-closed instead of silently regenerating.
    /// </summary>
    internal static class LedgerDirtyMarker
    {
        public static string PathFor(string ledgerPath)
        {
            return ledgerPath + ".dirty";
        }

        public static void Mark(string ledgerPath, string reason)
        {
            string markerPath = PathFor(ledgerPath);
            string directory = Path.GetDirectoryName(markerPath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }
            File.WriteAllText(
                markerPath,
                DateTime.UtcNow.ToString("o") + " " + (reason ?? ""),
                new UTF8Encoding(false));
        }

        public static string TryRead(string ledgerPath)
        {
            string markerPath = PathFor(ledgerPath);
            if (!File.Exists(markerPath))
            {
                return null;
            }
            try
            {
                string text = File.ReadAllText(markerPath).Trim();
                if (text.Length > 160)
                {
                    text = text.Substring(0, 160) + "…";
                }
                return string.IsNullOrEmpty(text) ? "dirty marker present" : text;
            }
            catch
            {
                return "dirty marker present";
            }
        }

        public static bool Clear(string ledgerPath)
        {
            try
            {
                string markerPath = PathFor(ledgerPath);
                if (File.Exists(markerPath))
                {
                    File.Delete(markerPath);
                }
                return true;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// A dirty marker written before a build can be auto-cleared when the
        /// loaded ledger was saved at or after the marker timestamp: the build
        /// finished its save but crashed before removing the marker.
        /// </summary>
        public static bool ShouldAutoRecover(string markerText, DateTime ledgerUpdatedUtc)
        {
            if (string.IsNullOrWhiteSpace(markerText))
            {
                return false;
            }
            string trimmed = markerText.Trim();
            int space = trimmed.IndexOf(' ');
            string token = space >= 0 ? trimmed.Substring(0, space) : trimmed;
            if (!DateTime.TryParse(
                    token,
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.RoundtripKind,
                    out DateTime markerUtc))
            {
                return false;
            }
            return ledgerUpdatedUtc.ToUniversalTime() >= markerUtc.ToUniversalTime();
        }
    }
}
