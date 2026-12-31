#if !FILE_WORKER
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace LightSpace
{
    internal sealed class FileGrantException : InvalidOperationException
    {
        internal FileGrantException(string message) : base(message) { }
    }

    // Paths terminate at this local, user-facing boundary. Keep each directory
    // open without FILE_SHARE_DELETE and check the final object before transfer.
    internal sealed class AuthorizedFolder : IDisposable
    {
        private const uint OpenLink = 0x00200000, DirectoryHandle = 0x02000000;
        private const uint OpenExisting = 3, CreateNew = 1;
        private readonly List<SafeFileHandle> pinned = new List<SafeFileHandle>();
        private readonly string folder;

        internal AuthorizedFolder(string path)
        {
            if (String.IsNullOrWhiteSpace(path) || path.Length < 3 || path[1] != ':' || path[2] != '\\' ||
                path.IndexOf(':', 2) >= 0 || path.IndexOf('/') >= 0)
                throw new FileGrantException("请选择本机固定磁盘上的文件夹。");

            string root = path.Substring(0, 3);
            var volume = new DriveInfo(root);
            if (volume.DriveType != DriveType.Fixed || !String.Equals(volume.DriveFormat, "NTFS", StringComparison.OrdinalIgnoreCase))
                throw new FileGrantException("文件任务仅支持本机 NTFS 固定磁盘。");
            folder = path.Length == 3 ? root : path.TrimEnd('\\');
            if (!String.Equals(Path.GetFullPath(folder), folder, StringComparison.OrdinalIgnoreCase))
                throw new FileGrantException("请使用文件夹的完整路径。");
            try
            {
                string current = root;
                Pin(current);
                if (folder.Length > 3)
                {
                    foreach (string child in folder.Substring(3).Split('\\'))
                    {
                        if (String.IsNullOrWhiteSpace(child) || child.EndsWith(".") || child.EndsWith(" "))
                            throw new FileGrantException("文件夹路径无效。");
                        current = Path.Combine(current, child);
                        Pin(current);
                    }
                }
            }
            catch { Dispose(); throw; }
        }

        private void Pin(string directory)
        {
            const uint readAttributes = 0x80;
            SafeFileHandle handle = CreateFile(directory, readAttributes, FileShare.ReadWrite, IntPtr.Zero,
                OpenExisting, OpenLink | DirectoryHandle, IntPtr.Zero);
            pinned.Add(handle);
            Verify(handle, directory, true);
        }

        private static FileInfoByHandle Verify(SafeFileHandle handle, string path, bool directory)
        {
            if (handle.IsInvalid) throw new FileGrantException("无法打开所选对象，请检查文件占用、权限或路径。");
            FileInfoByHandle info;
            FileIsolation.Require(GetFileInformationByHandle(handle, out info));
            const FileAttributes blocked = FileAttributes.ReparsePoint | FileAttributes.Device | FileAttributes.Offline;
            if ((info.Attributes & blocked) != 0 || directory != ((info.Attributes & FileAttributes.Directory) != 0))
                throw new FileGrantException("不支持重解析点、设备、脱机文件或目录跳转。");
            if (!directory && (info.Links != 1 || (info.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0))
                throw new FileGrantException("不支持硬链接、隐藏文件或系统文件。");
            var actual = new StringBuilder(1024);
            uint chars = GetFinalPathNameByHandle(handle, actual, actual.Capacity, 0);
            if (chars == 0 || chars >= actual.Capacity ||
                !String.Equals(actual.ToString(), @"\\?\" + path, StringComparison.OrdinalIgnoreCase))
                throw new FileGrantException("无法确认所选对象的最终位置。");
            return info;
        }

        private static bool TextFile(string name)
        {
            return name.EndsWith(".txt", StringComparison.OrdinalIgnoreCase) ||
                   name.EndsWith(".md", StringComparison.OrdinalIgnoreCase);
        }

        internal static void ValidateName(string name)
        {
            if (String.IsNullOrWhiteSpace(name) || !TextFile(name))
                throw new FileGrantException("请输入不含路径的 .txt 或 .md 文件名，最长 128 字符。");
            CheckComponent(name);
        }

        private static void CheckComponent(string name)
        {
            if (String.IsNullOrWhiteSpace(name) || name.Length > 128 ||
                name[0] == '.' || name[0] == ' ' || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                throw new FileGrantException("请使用有效的单个文件名，最长 128 字符。");
            foreach (char ch in name)
                if (Char.IsControl(ch) || Char.GetUnicodeCategory(ch) == UnicodeCategory.Format)
                    throw new FileGrantException("文件名包含不可见控制字符。");
            FileWire.Utf8.GetByteCount(name);
            int dot = name.IndexOf('.');
            if (dot < 0) throw new FileGrantException("文件名缺少扩展名。");
            string stem = name.Substring(0, dot).TrimEnd().ToUpperInvariant();
            if (stem == "NUL" || stem == "CON" || stem == "PRN" || stem == "AUX" || stem == "CONIN$" ||
                stem == "CONOUT$" || stem == "CLOCK$" || (stem.Length == 4 &&
                (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal)) &&
                "0123456789¹²³".IndexOf(stem[3]) >= 0))
                throw new FileGrantException("请避开系统保留的设备名。");
        }

        internal IEnumerable<string> InputNames()
        {
            if (folder.Length == 3) throw new FileGrantException("请选定具体任务文件夹，不能授权整个磁盘。");
            int scanned = 0;
            foreach (string path in Directory.EnumerateFiles(folder, "*", SearchOption.TopDirectoryOnly))
            {
                if (++scanned > 4096) throw new FileGrantException("所选目录文件过多，请选择较小的任务文件夹。");
                string name = Path.GetFileName(path);
                if (!TextFile(name) || name.StartsWith(".", StringComparison.Ordinal)) continue;
                if ((File.GetAttributes(path) & (FileAttributes.Hidden | FileAttributes.System)) != 0) continue;
                ValidateName(name);
                yield return name;
            }
        }

        internal SafeFileHandle OpenInput(string name, out int size)
        {
            ValidateName(name);
            return OpenChecked(name, FileWire.MaxBytes, out size);
        }

        // Only the two private, worker-created project files. This entry point
        // cannot select a path, filename, extension or transfer limit.
        internal SafeFileHandle OpenProjectFile(bool input, out int size)
        {
            var root = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
            const string prefix = "LightSpace-Task-";
            Guid id;
            if (!root.Name.StartsWith(prefix, StringComparison.Ordinal) ||
                !Guid.TryParseExact(root.Name.Substring(prefix.Length), "N", out id) || id == Guid.Empty ||
                !String.Equals(folder, Path.Combine(root.FullName, "work"), StringComparison.OrdinalIgnoreCase))
                throw new FileGrantException("无法核对本次练习目录。");
            return OpenChecked(input ? "input.txt" : "main.py", 8192, out size);
        }

        // Local file picker only. No new formats in the original file MCP.
        internal static byte[] SnapshotFile(string path, string[] extensions, int maximum)
        {
            string name = Path.GetFileName(path);
            CheckComponent(name);
            string ext = Path.GetExtension(name).TrimStart('.').ToLowerInvariant();
            if (Array.IndexOf(extensions, ext) < 0 || Path.Combine(Path.GetDirectoryName(path), name) != path)
                throw new FileGrantException("文件格式或路径不符合本次任务。");
            using (var folder = new AuthorizedFolder(Path.GetDirectoryName(path)))
            {
                int size;
                using (var input = folder.OpenChecked(name, maximum, out size))
                using (var stream = new FileStream(input, FileAccess.Read))
                using (var reader = new BinaryReader(stream))
                {
                    byte[] data = reader.ReadBytes(size);
                    if (size == 0 || data.Length != size) throw new FileGrantException("文件为空或没有读完。");
                    return data;
                }
            }
        }

        private SafeFileHandle OpenChecked(string name, int maximum, out int size)
        {
            string path = Path.Combine(folder, name);
            const uint genericRead = 0x80000000;
            var handle = CreateFile(path, genericRead, FileShare.Read, IntPtr.Zero, OpenExisting, OpenLink, IntPtr.Zero);
            try
            {
                var info = Verify(handle, path, false);
                if (info.SizeHigh != 0 || info.SizeLow > maximum)
                {
                    if (maximum == FileWire.MaxBytes) throw new FileRequestException(FileResult.Size);
                    throw new FileGrantException("文件过大，最多 " + (maximum / 1024) + " KiB。");
                }
                size = (int)info.SizeLow;
                return handle;
            }
            catch { handle.Dispose(); throw; }
        }

        internal void ExportNew(string name, Action<SafeFileHandle> write)
        {
            ValidateName(name);
            string path = Path.Combine(folder, name);
            const uint newFileAccess = 0x40000000 | 0x10000 | 0x80; // write, remove on failure, inspect
            using (var handle = CreateFile(path, newFileAccess, FileShare.None, IntPtr.Zero, CreateNew, OpenLink, IntPtr.Zero))
            {
                if (handle.IsInvalid) throw new FileGrantException("无法创建新文件，请检查权限并使用未占用的文件名。");
                try
                {
                    Verify(handle, path, false);
                    write(handle);
                }
                catch
                {
                    // Mark only the file object created by this call, never resolve the path again.
                    byte delete = 1;
                    if (!SetFileInformationByHandle(handle, 4 /* FileDispositionInfo */, ref delete, 1))
                        throw new FileGrantException("导出失败，未能确认半成品已清理，请检查目标文件。");
                    throw;
                }
            }
        }

        // Called by AgentFolder only for read-only files created inside a
        // disposable task. Delete that exact link, never change file attributes
        // or permissions. Verify rejects hard links, aliases and reparse points.
        internal void DeleteReadOnlyScratch(string name)
        {
            if (String.IsNullOrWhiteSpace(name) || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                name.EndsWith(".") || name.EndsWith(" ")) throw new IOException("Unexpected temporary name");
            string path = Path.Combine(folder, name);
            const uint removeAndInspect = 0x10000 | 0x80;
            using (var handle = CreateFile(path, removeAndInspect, FileShare.None, IntPtr.Zero, OpenExisting, OpenLink, IntPtr.Zero))
            {
                var info = Verify(handle, path, false);
                uint flags = 0x1 | 0x10; // DELETE | IGNORE_READONLY_ATTRIBUTE
                if ((info.Attributes & FileAttributes.ReadOnly) == 0 ||
                    !SetFileInformationByHandle(handle, 21 /* FileDispositionInfoEx */, ref flags, 4))
                    throw new IOException("无法清理任务中的只读临时文件。");
            }
        }

        public void Dispose()
        {
            foreach (var handle in pinned) handle.Dispose();
            pinned.Clear();
        }

        [StructLayout(LayoutKind.Sequential)]
        struct FileInfoByHandle
        {
            internal FileAttributes Attributes;
            internal System.Runtime.InteropServices.ComTypes.FILETIME Created, Accessed, Written;
            internal uint Serial, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
        }
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern SafeFileHandle CreateFile(string name, uint access, FileShare share,
            IntPtr security, uint creation, uint flags, IntPtr template);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetFileInformationByHandle(SafeFileHandle file, out FileInfoByHandle info);
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern uint GetFinalPathNameByHandle(SafeFileHandle file, StringBuilder result, int capacity, uint flags);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool SetFileInformationByHandle(SafeFileHandle file, int info, ref byte data, uint size);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool SetFileInformationByHandle(SafeFileHandle file, int info, ref uint data, uint size);
    }
}
#endif
