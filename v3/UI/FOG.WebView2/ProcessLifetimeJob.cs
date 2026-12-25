using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace FOG.WebView2;

internal sealed class ProcessLifetimeJob : IDisposable
{
	private struct BasicLimits
	{
		public long ProcessTime;

		public long JobTime;

		public uint Flags;

		public nuint MinimumWorkingSet;

		public nuint MaximumWorkingSet;

		public uint ActiveProcessLimit;

		public nuint Affinity;

		public uint PriorityClass;

		public uint SchedulingClass;
	}

	private struct IoCounters
	{
		public ulong ReadOperations;

		public ulong WriteOperations;

		public ulong OtherOperations;

		public ulong ReadBytes;

		public ulong WriteBytes;

		public ulong OtherBytes;
	}

	private struct ExtendedLimits
	{
		public BasicLimits Basic;

		public IoCounters Io;

		public nuint ProcessMemory;

		public nuint JobMemory;

		public nuint PeakProcessMemory;

		public nuint PeakJobMemory;
	}

	private readonly SafeFileHandle _handle;

	public ProcessLifetimeJob()
	{
		_handle = CreateJobObject(IntPtr.Zero, null);
		if (_handle.IsInvalid)
		{
			throw new Win32Exception(Marshal.GetLastWin32Error());
		}
		ExtendedLimits info = new ExtendedLimits
		{
			Basic = new BasicLimits
			{
				Flags = 8192u
			}
		};
		if (!SetInformationJobObject(_handle, 9, ref info, (uint)Marshal.SizeOf<ExtendedLimits>()))
		{
			int lastWin32Error = Marshal.GetLastWin32Error();
			_handle.Dispose();
			throw new Win32Exception(lastWin32Error);
		}
	}

	public void Attach(Process process)
	{
		if (!AssignProcessToJobObject(_handle, process.SafeHandle))
		{
			throw new Win32Exception(Marshal.GetLastWin32Error());
		}
	}

	public void Dispose()
	{
		_handle.Dispose();
	}

	[DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
	private static extern SafeFileHandle CreateJobObject(nint attributes, string? name);

	[DllImport("kernel32.dll", SetLastError = true)]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static extern bool SetInformationJobObject(SafeFileHandle job, int infoClass, ref ExtendedLimits info, uint length);

	[DllImport("kernel32.dll", SetLastError = true)]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static extern bool AssignProcessToJobObject(SafeFileHandle job, SafeProcessHandle process);
}
