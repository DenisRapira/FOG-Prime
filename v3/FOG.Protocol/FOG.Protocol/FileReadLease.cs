using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace FOG.Protocol;

[SupportedOSPlatform("windows")]
public sealed class FileReadLease : IDisposable
{
	private List<IDisposable>? _handles = new List<IDisposable>();

	public static FileReadLease LockDirectories(params string[] paths)
	{
		FileReadLease fileReadLease = new FileReadLease();
		try
		{
			foreach (string item in from path in paths.SelectMany(Ancestors).Distinct(StringComparer.OrdinalIgnoreCase)
				orderby path.Length
				select path)
			{
				SafeFileHandle safeFileHandle = CreateFileW(item, 0u, FileShare.ReadWrite, IntPtr.Zero, FileMode.Open, 35651584u, IntPtr.Zero);
				if (safeFileHandle.IsInvalid)
				{
					int lastWin32Error = Marshal.GetLastWin32Error();
					safeFileHandle.Dispose();
					throw new IOException("Cannot lock trusted directory.", new Win32Exception(lastWin32Error));
				}
				fileReadLease._handles.Add(safeFileHandle);
				RejectReparsePoint(item);
			}
			return fileReadLease;
		}
		catch
		{
			fileReadLease.Dispose();
			throw;
		}
	}

	public FileStream OpenRead(string path)
	{
		ObjectDisposedException.ThrowIf(_handles == null, this);
		RejectReparsePoint(path);
		FileStream fileStream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
		_handles.Add(fileStream);
		RejectReparsePoint(path);
		return fileStream;
	}

	private static IEnumerable<string> Ancestors(string path)
	{
		for (DirectoryInfo directory = new DirectoryInfo(Path.GetFullPath(path)); directory != null; directory = directory.Parent)
		{
			yield return directory.FullName;
		}
	}

	private static void RejectReparsePoint(string path)
	{
		if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
		{
			throw new InvalidDataException("Trusted paths must not contain reparse points.");
		}
	}

	public void Dispose()
	{
		List<IDisposable> list = Interlocked.Exchange(ref _handles, null);
		if (list != null)
		{
			for (int num = list.Count - 1; num >= 0; num--)
			{
				list[num].Dispose();
			}
		}
	}

	[DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
	private static extern SafeFileHandle CreateFileW(string path, uint access, FileShare share, nint security, FileMode creation, uint flags, nint template);
}
