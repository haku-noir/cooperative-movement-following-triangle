using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using UnityEngine;

namespace FullBodyFollow
{
    /// <summary>
    /// Reads the settings the REBOCAP PC client saves on disk and proposes values for the client checklist.
    /// The file formats are undocumented (observed with the client installed on 2025-12-03), so:
    /// only fields whose key was found are filled, the rest are reported as not read,
    /// and the operator's confirmation is always cleared so the values are compared with the client by eye.
    /// </summary>
    public static class RebocapClientFiles
    {
        public const string DefaultFolder = @"C:\Program Files (x86)\Rebocap\data";
        public const string ConfigName = "config.data", DeviceName = "current_device_info.json";
        public const string Source = "rebocap-client-files";
        /// <summary>Value of a key whose content is a back-reference that this reader does not resolve.</summary>
        public static readonly object Unresolved = "(unresolved back-reference)";

        [Serializable] private sealed class DeviceFile { public double update_ts; public Device[] devices; }
        [Serializable] private sealed class Device { public int node; public bool anti_magnet_mode; public float anti_magnet_strength; }

        /// <summary>Reads both files from the folder. A missing file leaves its fields unread.</summary>
        public static string ApplyFolder(ClientChecklist checklist, string folder, uint port)
        {
            if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder)) throw new DirectoryNotFoundException("REBOCAP client data folder not found: " + folder);
            string config = Path.Combine(folder, ConfigName), device = Path.Combine(folder, DeviceName);
            bool hasConfig = File.Exists(config), hasDevice = File.Exists(device);
            if (!hasConfig && !hasDevice) throw new FileNotFoundException("Neither " + ConfigName + " nor " + DeviceName + " is in " + folder);
            return Apply(checklist, hasConfig ? File.ReadAllBytes(config) : null, hasDevice ? File.ReadAllText(device) : null,
                hasConfig ? File.GetLastWriteTimeUtc(config) : (DateTime?)null, hasDevice ? File.GetLastWriteTimeUtc(device) : (DateTime?)null, port);
        }

        /// <summary>Fills what can be read, clears the confirmation and returns the report that is also stored in the checklist.</summary>
        public static string Apply(ClientChecklist checklist, byte[] configData, string deviceJson, DateTime? configModifiedUtc, DateTime? deviceModifiedUtc, uint port)
        {
            if (checklist == null) throw new ArgumentNullException(nameof(checklist));
            // Parse everything before changing the checklist, so a broken file leaves it untouched.
            var config = configData == null ? null : ParseConfig(configData);
            DeviceFile devices = null;
            if (deviceJson != null)
            {
                devices = JsonUtility.FromJson<DeviceFile>(deviceJson);
                if (devices == null || devices.devices == null || devices.devices.Length == 0) throw new FormatException(DeviceName + " has no devices.");
            }
            var read = new List<string>(); var unread = new List<string>(); var notes = new List<string>();

            if (config == null) unread.Add("mode, sixAxis, groundIk, aiEngine, doubleTapReset (" + ConfigName + " missing)");
            else
            {
                if (config.TryGetValue("MainWindow.mode", out object mode) && mode is string modeText && !ReferenceEquals(mode, Unresolved)) { checklist.mode = modeText; read.Add("mode=" + modeText + " <- MainWindow.mode"); }
                else unread.Add("mode");
                Bool(config, ".cal_six_axis_mode", "sixAxis", v => checklist.sixAxis = v, read, unread);
                Bool(config, ".use_ground_ik1", "groundIk", v => checklist.groundIk = v, read, unread);
                Bool(config, "pc.pc_use_ai_engine", "aiEngine", v => checklist.aiEngine = v, read, unread);
                Bool(config, "pc.pc_chest_double_click_function", "doubleTapReset", v => checklist.doubleTapReset = v, read, unread);
                foreach (string key in new[] { "pc.cal_pc_auto_reset_interval", "pc.pc_root_double_click_function", "pc.pc_ai_engine_mode", "pc.cal_pc_use_cache" })
                    if (config.TryGetValue(key, out object raw)) notes.Add(key + "=" + Show(raw));
                if (config.TryGetValue("ws.ws_port", out object wsPort) && wsPort is long portValue && portValue != port)
                    notes.Add("WARNING: client ws_port=" + portValue + " differs from this app's port " + port);
            }
            // The meaning of these keys is not established, so they are shown above as raw values and never filled.
            unread.Add("autoReset (check by eye)"); unread.Add("bufferMs"); unread.Add("magneticCalibrationUtc");

            if (devices == null) unread.Add("antiMagnetic, magneticTolerance (" + DeviceName + " missing)");
            else
            {
                bool sameMode = devices.devices.All(d => d.anti_magnet_mode == devices.devices[0].anti_magnet_mode);
                bool sameStrength = devices.devices.All(d => Mathf.Approximately(d.anti_magnet_strength, devices.devices[0].anti_magnet_strength));
                if (sameMode) { checklist.antiMagnetic = devices.devices[0].anti_magnet_mode; read.Add("antiMagnetic=" + checklist.antiMagnetic + " <- anti_magnet_mode of " + devices.devices.Length + " devices"); }
                else unread.Add("antiMagnetic (devices differ)");
                if (sameStrength) { checklist.magneticTolerance = devices.devices[0].anti_magnet_strength; read.Add("magneticTolerance=" + checklist.magneticTolerance.ToString(CultureInfo.InvariantCulture) + " <- anti_magnet_strength"); }
                else unread.Add("magneticTolerance (devices differ)");
            }

            var report = new StringBuilder();
            report.Append("Read: ").Append(read.Count == 0 ? "nothing" : string.Join("; ", read));
            report.Append("\nNOT read: ").Append(string.Join("; ", unread));
            if (notes.Count > 0) report.Append("\nRaw values (meaning unverified): ").Append(string.Join("; ", notes));
            report.Append("\nFiles: ").Append(ConfigName).Append(' ').Append(Stamp(configModifiedUtc)).Append(", ").Append(DeviceName).Append(' ').Append(Stamp(deviceModifiedUtc));
            checklist.source = Source; checklist.sourceNote = report.ToString(); checklist.confirmed = false;
            return checklist.sourceNote;
        }

        private static void Bool(Dictionary<string, object> config, string key, string field, Action<bool> set, List<string> read, List<string> unread)
        {
            if (config.TryGetValue(key, out object value) && value is bool flag) { set(flag); read.Add(field + "=" + flag + " <- " + key.TrimStart('.')); }
            else unread.Add(field);
        }
        private static string Show(object value) => value == null ? "null" : Convert.ToString(value, CultureInfo.InvariantCulture);
        private static string Stamp(DateTime? utc) => utc.HasValue ? utc.Value.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture) : "missing";

        /// <summary>
        /// Reads the client's config.data as "section.key" -> value (top-level keys are ".key").
        /// It walks the serialized tokens as data only; nothing in the file is executed, and any token outside
        /// the small set seen in the client's file stops the read with an error.
        /// </summary>
        public static Dictionary<string, object> ParseConfig(byte[] data)
        {
            if (data == null) throw new ArgumentNullException(nameof(data));
            var result = new Dictionary<string, object>();
            string section = "", pendingKey = null; bool inSection = false, stopped = false; int i = 0;
            void Need(int count) { if (i + count > data.Length) throw new FormatException("config.data is truncated at byte " + i); }
            void Value(object value)
            {
                if (pendingKey == null)
                {
                    if (!(value is string name) || ReferenceEquals(value, Unresolved)) throw new FormatException("config.data: expected a key before byte " + i);
                    pendingKey = name; return;
                }
                result[section + "." + pendingKey] = value; pendingKey = null;
            }
            while (i < data.Length && !stopped)
            {
                byte op = data[i++];
                switch (op)
                {
                    case 0x80: Need(1); i += 1; break;                                   // protocol header
                    case 0x95: Need(8); i += 8; break;                                   // frame header
                    case (byte)'(': break;                                               // mark
                    case 0x94: break;                                                    // memoize (numbering not used, see back-references)
                    case 0x88: Value(true); break;
                    case 0x89: Value(false); break;
                    case (byte)'N': Value(null); break;
                    case (byte)'K': Need(1); Value((long)data[i]); i += 1; break;
                    case (byte)'M': Need(2); Value((long)(data[i] | data[i + 1] << 8)); i += 2; break;
                    case (byte)'J': Need(4); Value((long)BitConverter.ToInt32(Little(data, i, 4), 0)); i += 4; break;
                    case (byte)'G': { Need(8); var bytes = Little(data, i, 8); Array.Reverse(bytes); Value(BitConverter.ToDouble(Little(bytes, 0, 8), 0)); i += 8; break; }
                    case 0x8c: { Need(1); int length = data[i]; i += 1; Need(length); Value(Encoding.UTF8.GetString(data, i, length)); i += length; break; }
                    case (byte)'X': { Need(4); int length = BitConverter.ToInt32(Little(data, i, 4), 0); i += 4; if (length < 0) throw new FormatException("config.data: bad string length"); Need(length); Value(Encoding.UTF8.GetString(data, i, length)); i += length; break; }
                    // A back-reference to an earlier value. The client's file starts without its header, so the numbering
                    // cannot be resolved reliably; the value is kept as "unresolved" and such a field is reported as not read.
                    case (byte)'h': Need(1); i += 1; Value(Unresolved); break;
                    case (byte)'j': Need(4); i += 4; Value(Unresolved); break;
                    case (byte)'}':
                        if (pendingKey == null) break;                  // the outermost table
                        if (inSection) throw new FormatException("config.data: nested table under " + section);
                        section = pendingKey; pendingKey = null; inSection = true; break;
                    case (byte)'u': case (byte)'s':
                        if (pendingKey != null) throw new FormatException("config.data: key without value: " + pendingKey);
                        if (inSection) { inSection = false; section = ""; }
                        break;
                    case (byte)'.': stopped = true; break;
                    default: throw new FormatException("config.data: unsupported token 0x" + op.ToString("x2") + " at byte " + (i - 1) + ". The client's file format may have changed.");
                }
            }
            if (!stopped) throw new FormatException("config.data has no end marker.");
            return result;
        }
        // Returns the bytes in little-endian order for BitConverter on this platform.
        private static byte[] Little(byte[] data, int offset, int count)
        {
            var bytes = new byte[count]; Array.Copy(data, offset, bytes, 0, count);
            if (!BitConverter.IsLittleEndian) Array.Reverse(bytes);
            return bytes;
        }
    }
}
