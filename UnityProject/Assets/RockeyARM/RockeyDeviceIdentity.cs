using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace RockeyArm
{
    internal sealed class RockeyDeviceBinding
    {
        public byte[] MainFingerprint = Array.Empty<byte>();
        public byte[][] MacFingerprints = Array.Empty<byte[]>();
        public string BoardSerial = string.Empty;
        public string CpuSignature = string.Empty;
        public string[] MacAddresses = Array.Empty<string>();

        public string Description =>
            "主板SN=" + BoardSerial + " | CPU=" + CpuSignature +
            " | 固定MAC=" + string.Join(",", MacAddresses);
    }

    internal static class RockeyDeviceIdentity
    {
        const int MacSlotCount = 2;
        const uint RSMB = 0x52534D42;

        public static bool TryCapture(uint appId, out RockeyDeviceBinding binding, out string error)
        {
            binding = new RockeyDeviceBinding();
            try
            {
                string boardSerial;
                string cpuSignature;
                string[] macAddresses;
#if UNITY_EDITOR_WIN || UNITY_STANDALONE_WIN
                boardSerial = ReadWindowsBoardSerial();
                cpuSignature = ReadWindowsCpuSignature();
                macAddresses = ReadWindowsMacAddresses();
#elif UNITY_EDITOR_LINUX || UNITY_STANDALONE_LINUX
                boardSerial = File.ReadAllText("/sys/class/dmi/id/board_serial");
                cpuSignature = ReadLinuxCpuSignature();
                macAddresses = ReadLinuxMacAddresses();
#else
                error = "当前平台不支持双系统硬件绑定";
                return false;
#endif
                string board = Normalize(boardSerial);
                string cpu = Normalize(cpuSignature);
                if (!IsValidBoardSerial(board))
                {
                    error = "主板序列号为空或是无效占位符: " + boardSerial.Trim();
                    return false;
                }
                if (cpu.Length == 0)
                {
                    error = "CPU签名读取失败";
                    return false;
                }

                var uniqueMacs = new SortedSet<string>(StringComparer.Ordinal);
                foreach (string mac in macAddresses)
                {
                    string normalized = NormalizeMac(mac);
                    if (normalized.Length != 0) uniqueMacs.Add(normalized);
                }
                if (uniqueMacs.Count == 0)
                {
                    error = "未筛选出固定物理MAC；Linux要求addr_assign_type=0，Windows排除虚拟/随机/本地管理地址";
                    return false;
                }

                var selectedMacs = new List<string>();
                foreach (string mac in uniqueMacs)
                {
                    if (selectedMacs.Count == MacSlotCount) break;
                    selectedMacs.Add(mac);
                }

                string domain = appId.ToString("X8", CultureInfo.InvariantCulture);
                binding.BoardSerial = board;
                binding.CpuSignature = cpu;
                binding.MacAddresses = selectedMacs.ToArray();
                binding.MainFingerprint = Hash("ROCKEY-MAIN-V5|" + domain + "|" + board + "|" + cpu);
                binding.MacFingerprints = new byte[selectedMacs.Count][];
                for (int i = 0; i < selectedMacs.Count; i++)
                    binding.MacFingerprints[i] = Hash("ROCKEY-MAC-V5|" + domain + "|" + selectedMacs[i]);

                error = string.Empty;
                return true;
            }
            catch (Exception ex)
            {
                error = "读取双系统硬件标识失败: " + ex.GetType().Name + ": " + ex.Message;
                return false;
            }
        }

        static byte[] Hash(string material)
        {
            using (var sha = SHA256.Create())
                return sha.ComputeHash(Encoding.UTF8.GetBytes(material));
        }

        static string Normalize(string value)
        {
            var result = new StringBuilder(value.Length);
            foreach (char c in value)
                if (!char.IsWhiteSpace(c)) result.Append(char.ToUpperInvariant(c));
            return result.ToString();
        }

        static bool IsValidBoardSerial(string board)
        {
            if (board.Length == 0) return false;
            switch (board)
            {
                case "NONE":
                case "DEFAULT":
                case "DEFAULTSTRING":
                case "UNKNOWN":
                case "NOTSPECIFIED":
                case "SYSTEMSERIALNUMBER":
                case "SERIALNUMBER":
                case "TOBEFILLEDBYO.E.M.":
                case "TOBEFILLEDBYOEM":
                case "0123456789":
                    return false;
            }
            foreach (char c in board)
                if (c != '0') return true;
            return false;
        }

        static string NormalizeMac(string value)
        {
            string hex = value.Trim().Replace(":", "").Replace("-", "").ToUpperInvariant();
            if (hex.Length != 12) return string.Empty;
            for (int i = 0; i < hex.Length; i++)
                if (!Uri.IsHexDigit(hex[i])) return string.Empty;
            return hex;
        }

#if UNITY_EDITOR_WIN || UNITY_STANDALONE_WIN
        static string ReadWindowsBoardSerial()
        {
            uint size = GetSystemFirmwareTable(RSMB, 0, IntPtr.Zero, 0);
            if (size == 0) throw new InvalidOperationException("GetSystemFirmwareTable未返回SMBIOS大小");

            IntPtr buffer = Marshal.AllocHGlobal((int)size);
            try
            {
                uint written = GetSystemFirmwareTable(RSMB, 0, buffer, size);
                if (written != size) throw new InvalidOperationException("SMBIOS读取长度不一致");
                byte[] raw = new byte[size];
                Marshal.Copy(buffer, raw, 0, raw.Length);
                return FindSmbiosBoardSerial(raw);
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }

        static string FindSmbiosBoardSerial(byte[] raw)
        {
            if (raw.Length < 8) throw new InvalidDataException("SMBIOS数据不足8字节");
            int tableLength = BitConverter.ToInt32(raw, 4);
            int end = Math.Min(raw.Length, 8 + tableLength);
            int offset = 8;
            while (offset + 4 <= end)
            {
                byte type = raw[offset];
                int formattedLength = raw[offset + 1];
                if (formattedLength < 4 || offset + formattedLength > end)
                    throw new InvalidDataException("SMBIOS结构长度无效");

                int stringsOffset = offset + formattedLength;
                int next = FindSmbiosStringEnd(raw, stringsOffset, end, out int stringsEnd);
                if (type == 2)
                {
                    if (formattedLength <= 7) throw new InvalidDataException("SMBIOS Type 2长度不足");
                    return ReadSmbiosString(raw, stringsOffset, stringsEnd, raw[offset + 7]);
                }
                if (type == 127 || next <= offset) break;
                offset = next;
            }
            throw new InvalidDataException("SMBIOS中没有主板Type 2序列号");
        }

        static int FindSmbiosStringEnd(byte[] raw, int offset, int end, out int stringsEnd)
        {
            for (int i = offset; i + 1 < end; i++)
            {
                if (raw[i] == 0 && raw[i + 1] == 0)
                {
                    stringsEnd = i + 1;
                    return i + 2;
                }
            }
            stringsEnd = end;
            return end;
        }

        static string ReadSmbiosString(byte[] raw, int offset, int end, int index)
        {
            if (index == 0) return string.Empty;
            int current = 1;
            int start = offset;
            for (int i = offset; i < end; i++)
            {
                if (raw[i] != 0) continue;
                if (current == index) return Encoding.ASCII.GetString(raw, start, i - start);
                current++;
                start = i + 1;
            }
            return string.Empty;
        }

        static string ReadWindowsCpuSignature()
        {
            string name = ReadWindowsRegistryString("ProcessorNameString");
            string identifier = ReadWindowsRegistryString("Identifier");
            Match match = Regex.Match(identifier,
                @"Family\s+(\d+)\s+Model\s+(\d+)\s+Stepping\s+(\d+)",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            if (!match.Success || name.Trim().Length == 0)
                throw new InvalidDataException("Windows CPU型号或family/model/stepping缺失: " + identifier);
            return match.Groups[1].Value + "/" + match.Groups[2].Value + "/" +
                   match.Groups[3].Value + "|" + name;
        }

        static string ReadWindowsRegistryString(string valueName)
        {
            const string keyPath = @"HARDWARE\DESCRIPTION\System\CentralProcessor\0";
            var hKeyLocalMachine = new IntPtr(unchecked((int)0x80000002));
            uint size = 0;
            int result = RegGetValue(hKeyLocalMachine, keyPath, valueName, 0x00000002,
                IntPtr.Zero, null, ref size);
            if (result != 0 || size == 0)
                throw new InvalidDataException("读取Windows CPU注册表失败: " + valueName + ", error=" + result);

            byte[] data = new byte[size];
            result = RegGetValue(hKeyLocalMachine, keyPath, valueName, 0x00000002,
                IntPtr.Zero, data, ref size);
            if (result != 0)
                throw new InvalidDataException("读取Windows CPU注册表内容失败: " + valueName + ", error=" + result);
            return Encoding.Unicode.GetString(data, 0, (int)size).TrimEnd('\0');
        }

        static string[] ReadWindowsMacAddresses()
        {
            var result = new List<string>();
            foreach (NetworkInterface nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.NetworkInterfaceType != NetworkInterfaceType.Ethernet &&
                    nic.NetworkInterfaceType != NetworkInterfaceType.Wireless80211)
                    continue;

                string description = (nic.Name + " " + nic.Description).ToLowerInvariant();
                if (ContainsAny(description, "virtual", "vpn", "vmware", "hyper-v", "virtualbox",
                        "docker", "bluetooth", "usb", "tether", "tap-windows", "wintun"))
                    continue;

                byte[] address = nic.GetPhysicalAddress().GetAddressBytes();
                if (!IsUsablePermanentMac(address)) continue;
                result.Add(BitConverter.ToString(address));
            }
            return result.ToArray();
        }

        [DllImport("kernel32", ExactSpelling = true)]
        static extern uint GetSystemFirmwareTable(uint provider, uint table, IntPtr buffer, uint bufferSize);

        [DllImport("advapi32", EntryPoint = "RegGetValueW", CharSet = CharSet.Unicode)]
        static extern int RegGetValue(IntPtr hKey, string subKey, string valueName, uint flags,
            IntPtr type, [Out] byte[] data, ref uint dataSize);
#endif

#if UNITY_EDITOR_LINUX || UNITY_STANDALONE_LINUX
        static string ReadLinuxCpuSignature()
        {
            string name = string.Empty;
            string family = string.Empty;
            string model = string.Empty;
            string stepping = string.Empty;
            foreach (string line in File.ReadLines("/proc/cpuinfo"))
            {
                int separator = line.IndexOf(':');
                if (separator < 0) continue;
                string key = line.Substring(0, separator).Trim();
                string value = line.Substring(separator + 1).Trim();
                if (key == "model name" && name.Length == 0) name = value;
                else if (key == "cpu family" && family.Length == 0) family = value;
                else if (key == "model" && model.Length == 0) model = value;
                else if (key == "stepping" && stepping.Length == 0) stepping = value;
            }
            if (name.Length == 0 || family.Length == 0 || model.Length == 0 || stepping.Length == 0)
                throw new InvalidDataException("/proc/cpuinfo缺少model name/cpu family/model/stepping");
            return family + "/" + model + "/" + stepping + "|" + name;
        }

        static string[] ReadLinuxMacAddresses()
        {
            var result = new List<string>();
            foreach (string path in Directory.GetDirectories("/sys/class/net"))
            {
                if (!Directory.Exists(Path.Combine(path, "device"))) continue;
                string ueventPath = Path.Combine(path, "device", "uevent");
                if (File.Exists(ueventPath))
                {
                    string uevent = File.ReadAllText(ueventPath);
                    if (uevent.IndexOf("DEVTYPE=usb", StringComparison.OrdinalIgnoreCase) >= 0)
                        continue;
                }
                if (File.ReadAllText(Path.Combine(path, "addr_assign_type")).Trim() != "0") continue;

                byte[] address = ParseMac(File.ReadAllText(Path.Combine(path, "address")));
                if (!IsUsablePermanentMac(address)) continue;
                result.Add(BitConverter.ToString(address));
            }
            return result.ToArray();
        }
#endif

        static bool ContainsAny(string value, params string[] parts)
        {
            foreach (string part in parts)
                if (value.IndexOf(part, StringComparison.Ordinal) >= 0) return true;
            return false;
        }

        static byte[] ParseMac(string value)
        {
            string hex = NormalizeMac(value);
            if (hex.Length != 12) return Array.Empty<byte>();
            var bytes = new byte[6];
            for (int i = 0; i < bytes.Length; i++)
                bytes[i] = byte.Parse(hex.Substring(i * 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            return bytes;
        }

        static bool IsUsablePermanentMac(byte[] address)
        {
            if (address.Length != 6) return false;
            if ((address[0] & 0x03) != 0) return false;
            foreach (byte b in address)
                if (b != 0) return true;
            return false;
        }
    }
}
