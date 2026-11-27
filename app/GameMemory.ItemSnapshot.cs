using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using System.Runtime.InteropServices;

namespace WildsBuff
{
    internal sealed partial class GameMemory
    {
        // Resolve in the target's PE32 images; a host GetProcAddress is never used.
        // API-set forwarders are deliberately unsupported and fail closed.
        bool IsResolveCopy(out uint address, out string msg)
        {
            address = 0;
            try
            {
                var modules = new Dictionary<string, Tuple<uint, uint>>(StringComparer.OrdinalIgnoreCase);
                using (var process = Process.GetProcessById((int)_pid))
                    foreach (ProcessModule module in process.Modules)
                    {
                        long start = module.BaseAddress.ToInt64();
                        if (start >= 0x10000 && start <= 0x7FFE0000 && module.ModuleMemorySize > 0)
                            modules[module.ModuleName] = Tuple.Create((uint)start, (uint)module.ModuleMemorySize);
                    }
                address = IsResolveExport(modules, "kernel32.dll", "ReadProcessMemory", new HashSet<string>(), 0);
                if (address == 0) { msg = "目标32位快照API导出或可执行页核对失败"; return false; }
                msg = "目标32位快照API已核对"; return true;
            }
            catch (Exception e) { msg = "目标快照API核对失败：" + e.Message; return false; }
        }

        uint IsResolveExport(Dictionary<string, Tuple<uint, uint>> modules, string moduleName,
            string symbol, HashSet<string> visited, int depth)
        {
            if (depth > 8 || moduleName.StartsWith("api-", StringComparison.OrdinalIgnoreCase)
                || moduleName.StartsWith("ext-", StringComparison.OrdinalIgnoreCase)) return 0;
            if (!moduleName.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) moduleName += ".dll";
            if (!visited.Add(moduleName.ToLowerInvariant() + "!" + symbol)
                || !modules.TryGetValue(moduleName, out var image)) return 0;
            uint start = image.Item1, size = image.Item2;
            byte[] dos = IsImageRead(start, size, 0, 64);
            if (dos == null || BitConverter.ToUInt16(dos, 0) != 0x5A4D) return 0;
            uint nt = BitConverter.ToUInt32(dos, 60);
            byte[] header = IsImageRead(start, size, nt, 0xF8);
            if (header == null || BitConverter.ToUInt32(header, 0) != 0x4550
                || BitConverter.ToUInt16(header, 4) != 0x14C
                || BitConverter.ToUInt16(header, 20) < 0xE0
                || BitConverter.ToUInt16(header, 24) != 0x10B
                || BitConverter.ToUInt32(header, 24 + 56) != size
                || BitConverter.ToUInt32(header, 24 + 92) < 1) return 0;
            uint export = BitConverter.ToUInt32(header, 24 + 96), length = BitConverter.ToUInt32(header, 24 + 100);
            if (export == 0 || length < 40 || (ulong)export + length > size) return 0;
            byte[] table = IsImageRead(start, size, export, 40);
            if (table == null) return 0;
            uint ordinalBase = BitConverter.ToUInt32(table, 16), functions = BitConverter.ToUInt32(table, 20),
                names = BitConverter.ToUInt32(table, 24), eat = BitConverter.ToUInt32(table, 28),
                npt = BitConverter.ToUInt32(table, 32), ordinals = BitConverter.ToUInt32(table, 36);
            if (functions == 0 || functions > 65536 || names > 65536) return 0;
            uint index = uint.MaxValue;
            if (symbol.StartsWith("#", StringComparison.Ordinal))
            {
                if (!uint.TryParse(symbol.Substring(1), out uint ordinal) || ordinal < ordinalBase) return 0;
                index = ordinal - ordinalBase;
            }
            else
            {
                byte[] pointers = IsImageRead(start, size, npt, checked((int)names * 4));
                byte[] indexes = IsImageRead(start, size, ordinals, checked((int)names * 2));
                if (pointers == null || indexes == null) return 0;
                for (int i = 0; i < names; i++)
                    if (IsImageString(start, size, BitConverter.ToUInt32(pointers, i * 4), size) == symbol)
                    { index = BitConverter.ToUInt16(indexes, i * 2); break; }
            }
            if (index >= functions || (ulong)eat + index * 4ul > uint.MaxValue) return 0;
            byte[] entry = IsImageRead(start, size, eat + index * 4, 4);
            if (entry == null) return 0;
            uint rva = BitConverter.ToUInt32(entry, 0);
            if (rva >= export && (ulong)rva < (ulong)export + length)
            {
                string forward = IsImageString(start, size, rva, export + length);
                int dot = forward == null ? -1 : forward.LastIndexOf('.');
                if (dot <= 0 || dot == forward.Length - 1) return 0;
                return IsResolveExport(modules, forward.Substring(0, dot), forward.Substring(dot + 1), visited, depth + 1);
            }
            if (rva == 0 || rva >= size || (ulong)start + rva > 0x7FFE0000) return 0;
            uint address = start + rva;
            Native.MEMORY_BASIC_INFORMATION page;
            if (Native.VirtualQueryEx(_h, P(address), out page,
                (nuint)Marshal.SizeOf<Native.MEMORY_BASIC_INFORMATION>()) == 0
                || page.State != Native.MEM_COMMIT || (page.Protect & 0x100) != 0
                || (page.Protect & 0xF0) == 0 || page.AllocationBase.ToInt64() != start) return 0;
            return address;
        }

        byte[] IsImageRead(uint start, uint size, uint rva, int count)
        {
            if (count < 0 || (ulong)rva + (uint)count > size || (ulong)start + rva + (uint)count > 0x80000000ul) return null;
            return count == 0 ? Array.Empty<byte>() : Read(start + rva, count);
        }
        string IsImageString(uint start, uint size, uint rva, uint limit)
        {
            var bytes = new List<byte>();
            for (uint i = 0; i < 256; i++)
            {
                if ((ulong)rva + i >= limit || (ulong)rva + i >= size) return null;
                byte[] b = IsImageRead(start, size, rva + i, 1);
                if (b == null) return null;
                if (b[0] == 0) return Encoding.ASCII.GetString(bytes.ToArray());
                if (b[0] > 0x7F) return null;
                bytes.Add(b[0]);
            }
            return null;
        }

        // EBP anchors the pushad frame. Locals [-256,-8] never overlap the
        // aligned FXSAVE area at roughly EBP-1152. API callees own lower stack.
        static void IsBegin(IiEmitter a)
        {
            a.B(0x9C, 0x60, 0x8B, 0xEC, 0x81, 0xEC); a.U(1152);
            a.B(0x83, 0xE4, 0xF0, 0x89, 0x65, 0xFC, 0x0F, 0xAE, 0x04, 0x24, 0xDB, 0xE3);
        }
        static void IsEnd(IiEmitter a)
        {
            a.B(0x8B, 0x65, 0xFC, 0x0F, 0xAE, 0x0C, 0x24, 0x8B, 0xE5, 0x61, 0x9D);
        }
        static void IsLoad(IiEmitter a, int register, int displacement)
        { a.B(0x8B, (byte)(0x85 + register * 8)); a.U(unchecked((uint)displacement)); }
        static void IsStore(IiEmitter a, int register, int displacement)
        { a.B(0x89, (byte)(0x85 + register * 8)); a.U(unchecked((uint)displacement)); }
        static void IsCopy(IiEmitter a, uint copy, int register, int offset, int count, int destination, string failure)
        {
            // lea eax,[source+offset]; address is never dereferenced here. Every
            // result is consumed only after BOOL success AND exact byte count.
            a.B(0x8D, (byte)(0x80 + register)); a.U(unchecked((uint)offset));
            a.B(0xC7, 0x45, 0xF8); a.U(0); // bytesRead=0
            a.B(0x8D, 0x55, 0xF8, 0x52, 0x68); a.U((uint)count);
            a.B(0x8D, 0x95); a.U(unchecked((uint)destination));
            a.B(0x52, 0x50, 0x6A, 0xFF, 0xB8); a.U(copy); a.B(0xFF, 0xD0);
            a.B(0x85, 0xC0); a.J(0x84, failure);
            a.B(0x81, 0x7D, 0xF8); a.U((uint)count); a.J(0x85, failure);
        }
    }
}
