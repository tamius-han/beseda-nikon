using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

// The camera through Windows' own driver (Windows Portable Devices, MTP vendor commands),
// so no driver has to be installed or swapped. COM is called through the method tables,
// as built-in COM interop does not work in assemblies that Godot can unload.
public class Wpd : ITransport
{
	[StructLayout(LayoutKind.Sequential)] struct Key { public Guid Set; public uint Id; }
	[StructLayout(LayoutKind.Explicit, Size = 24)] struct Variant { [FieldOffset(0)] public ushort Type; [FieldOffset(8)] public uint Number; }

	[DllImport("ole32")] static extern int CoInitializeEx(IntPtr reserved, uint model);
	[DllImport("ole32")] static extern int CoCreateInstance(in Guid clsid, IntPtr outer, uint context, in Guid iid, out IntPtr made);

	// the method signatures; the number given to Method() is the place in the table
	delegate int GetDevices(IntPtr self, [Out] IntPtr[] ids, ref uint count);
	delegate int OpenDevice(IntPtr self, [MarshalAs(UnmanagedType.LPWStr)] string id, IntPtr info);
	delegate int SendCommand(IntPtr self, uint flags, IntPtr parameters, out IntPtr results);
	delegate int Plain(IntPtr self);
	delegate int SetString(IntPtr self, in Key key, [MarshalAs(UnmanagedType.LPWStr)] string value);
	delegate int GetString(IntPtr self, in Key key, out IntPtr value);
	delegate int SetNumber(IntPtr self, in Key key, uint value);
	delegate int GetNumber(IntPtr self, in Key key, out uint value);
	delegate int SetLong(IntPtr self, in Key key, ulong value);
	delegate int GetLong(IntPtr self, in Key key, out ulong value);
	delegate int SetGuid(IntPtr self, in Key key, in Guid value);
	delegate int SetBuffer(IntPtr self, in Key key, byte[] value, uint size);
	delegate int GetBuffer(IntPtr self, in Key key, out IntPtr value, out uint size);
	delegate int SetObject(IntPtr self, in Key key, IntPtr value);
	delegate int AddVariant(IntPtr self, in Variant value);

	static T Method<T>(IntPtr self, int place) where T : Delegate =>
		Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(self), place * IntPtr.Size));

	static void Check(int hr)
	{
		if (hr < 0) throw new IOException($"Windows camera driver: error 0x{hr:X8}");
	}

	static IntPtr Make(string clsid, string iid)
	{
		CoInitializeEx(IntPtr.Zero, 0); // harmless if this thread has done it
		Check(CoCreateInstance(new Guid(clsid), IntPtr.Zero, 1, new Guid(iid), out var made));
		return made;
	}

	static IntPtr Values() => Make("0C15D503-D017-47CE-9016-7B3F978721CC", "6848F6F2-3155-4F86-B6F5-263EEEAB3143");

	// the Z50s that Windows' driver holds
	public static string[] List()
	{
		if (!OperatingSystem.IsWindows()) return [];
		try
		{
			var manager = Make("0AF10CEC-2ECD-4B92-9581-34F6AE0637F3", "A1567595-4C2F-4574-A6FA-ECEF917B9A40");
			try
			{
				var get = Method<GetDevices>(manager, 3);
				uint count = 0;
				Check(get(manager, null, ref count));
				var ids = new IntPtr[count];
				if (count > 0) Check(get(manager, ids, ref count));
				return ids.Take((int)count).Select(p =>
				{
					var id = Marshal.PtrToStringUni(p);
					Marshal.FreeCoTaskMem(p);
					return id;
				}).Where(id => id.Contains("vid_04b0&pid_0444", StringComparison.OrdinalIgnoreCase)).ToArray();
			}
			finally { Marshal.Release(manager); }
		}
		catch (Exception e) { Godot.GD.PrintErr($"listing cameras: {e.Message}"); return []; }
	}

	// Windows' driver where it has the camera, else libusb (Linux, or a WinUSB driver)
	public static ITransport OpenCamera(byte? bus = null, byte address = 0)
	{
		var ids = List();
		return ids.Length > 0 ? new Wpd(ids[0]) : new Usb(bus, address);
	}

	IntPtr device;

	public Wpd(string id)
	{
		device = Make("F7C0039A-4762-488A-B4B3-760EF9A1BA9B", "625E2DF8-6392-4CF0-9AD1-3CFA5F17775C");
		var info = Values();
		try { Check(Method<OpenDevice>(device, 3)(device, id, info)); }
		catch { Marshal.Release(device); throw; }
		finally { Marshal.Release(info); }
	}

	static readonly Guid Common = new("F0422A9C-5DC8-4440-B5BD-5DF28835658A");
	static readonly Guid Mtp = new("4D545058-1A2E-4106-A357-771E0819FC56");
	static Key P(uint id) => new() { Set = Mtp, Id = id };

	// one driver command; the caller releases the result
	IntPtr Command(uint command, Action<IntPtr> fill)
	{
		var values = Values();
		try
		{
			Check(Method<SetGuid>(values, 27)(values, new Key { Set = Common, Id = 1001 }, Mtp));
			Check(Method<SetNumber>(values, 9)(values, new Key { Set = Common, Id = 1002 }, command));
			fill(values);
			Check(Method<SendCommand>(device, 4)(device, 0, values, out var results));
			// GetErrorValue: how the driver got on
			if (Method<GetNumber>(results, 20)(results, new Key { Set = Common, Id = 1003 }, out var failed) >= 0 && (int)failed < 0)
			{
				Marshal.Release(results);
				Check((int)failed);
			}
			return results;
		}
		finally { Marshal.Release(values); }
	}

	public (ushort code, byte[] data) Transact(ushort op, uint[] args, byte[] send = null)
	{
		// the session belongs to Windows' driver: it is neither opened nor closed here
		if (op is 0x1002 or 0x1003) return (0x2001, []);

		void Request(IntPtr values)
		{
			var list = Make("08A99E2F-6D6D-4B80-AF5A-BAF2BCBE4CB9", "89B2E422-4F1B-4316-BCEF-A44AFEA83EB3");
			try
			{
				foreach (var a in args) Check(Method<AddVariant>(list, 5)(list, new Variant { Type = 19, Number = a }));
				Check(Method<SetNumber>(values, 9)(values, P(1001), op));
				Check(Method<SetObject>(values, 33)(values, P(1002), list));
			}
			finally { Marshal.Release(list); }
			if (send != null) Check(Method<SetLong>(values, 13)(values, P(1007), (ulong)send.Length));
		}

		// Commands that return data and those that take none are told apart by the opcode:
		// Nikon's operations that only change something have no data phase.
		bool none = send == null && op is 0x90C0 or 0x90C1 or 0x90C2 or 0x90C8 or 0x9201 or 0x9202 or 0x9204 or 0x9205
			or 0x9207 or 0x920A or 0x920B or 0x100E or 0x100B;
		var started = Command(send != null ? 14u : none ? 12u : 13u, Request);
		if (none) return Finish(started, []);

		string context;
		ulong total = 0;
		try
		{
			Check(Method<GetString>(started, 8)(started, P(1006), out var text));
			context = Marshal.PtrToStringUni(text);
			Marshal.FreeCoTaskMem(text);
			if (send == null) Check(Method<GetLong>(started, 14)(started, P(1007), out total));
		}
		finally { Marshal.Release(started); }

		void Context(IntPtr values) => Check(Method<SetString>(values, 7)(values, P(1006), context));

		var data = new MemoryStream();
		if (send != null)
			Marshal.Release(Command(16, values =>
			{
				Context(values);
				Check(Method<SetNumber>(values, 9)(values, P(1010), (uint)send.Length));
				Check(Method<SetBuffer>(values, 29)(values, P(1012), send, (uint)send.Length));
			}));
		else
			while ((ulong)data.Length < total)
			{
				uint want = (uint)Math.Min(total - (ulong)data.Length, 1 << 20);
				var part = Command(15, values =>
				{
					Context(values);
					Check(Method<SetNumber>(values, 9)(values, P(1008), want));
					Check(Method<SetBuffer>(values, 29)(values, P(1012), new byte[want], want));
				});
				try
				{
					Check(Method<GetBuffer>(part, 30)(part, P(1012), out var buffer, out var size));
					var bytes = new byte[size];
					Marshal.Copy(buffer, bytes, 0, (int)size);
					Marshal.FreeCoTaskMem(buffer);
					data.Write(bytes);
					if (size == 0) break;
				}
				finally { Marshal.Release(part); }
			}
		return Finish(Command(17, Context), data.ToArray());
	}

	static (ushort, byte[]) Finish(IntPtr results, byte[] data)
	{
		try
		{
			Check(Method<GetNumber>(results, 10)(results, P(1003), out var code));
			return ((ushort)code, data);
		}
		finally { Marshal.Release(results); }
	}

	public void Dispose()
	{
		if (device == IntPtr.Zero) return;
		Method<Plain>(device, 8)(device); // Close
		Marshal.Release(device);
		device = IntPtr.Zero;
	}
}
