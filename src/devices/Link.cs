using Godot;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;

// One network connection of this machine. Sockets made here are tied to it, so that a
// camera's Wi-Fi without internet access is reachable while another network is the default.
public record Link(string Id, string Name, IPAddress Address, IPAddress Gateway, long Handle = 0)
{
	[DllImport("android")] static extern int android_setsocknetwork(ulong network, int fd);

	public TcpClient NewClient()
	{
		var c = new TcpClient(AddressFamily.InterNetwork) { ReceiveTimeout = 10000 };
		try
		{
			// Android routes by network, not by source address
			if (OperatingSystem.IsAndroid()) android_setsocknetwork((ulong)Handle, (int)c.Client.Handle);
			// SO_BINDTODEVICE: tells apart two networks that use the same addresses
			else if (OperatingSystem.IsLinux()) c.Client.SetRawSocketOption(1, 25, Encoding.ASCII.GetBytes(Id));
		}
		catch (Exception e) { GD.Print($"{Name}: not bound to the interface: {e.Message}"); }
		try { c.Client.Bind(new IPEndPoint(Address, 0)); }
		catch { c.Dispose(); throw; }
		return c;
	}

	static Dictionary<string, string> names = new();
	static string namedFor;

	public static Link[] List()
	{
		try { return OperatingSystem.IsAndroid() ? Android() : Desktop(); }
		catch (Exception e) { GD.PrintErr($"listing networks: {e.Message}"); return []; }
	}

	static Link[] Desktop()
	{
		var found = new List<(NetworkInterface Nic, IPAddress Address, IPAddress Gateway)>();
		foreach (var n in NetworkInterface.GetAllNetworkInterfaces())
		{
			if (n.OperationalStatus != OperationalStatus.Up || n.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
			var p = n.GetIPProperties();
			var address = p.UnicastAddresses.Select(u => u.Address).FirstOrDefault(V4);
			if (address == null) continue;
			found.Add((n, address, p.GatewayAddresses.Select(g => g.Address).FirstOrDefault(V4)));
		}
		// leave out bridges, containers and VPNs, unless nothing else is left
		var real = found.Where(f => Physical(f.Nic)).ToList();
		if (real.Count > 0) found = real;

		var ids = string.Join(",", found.Select(f => $"{f.Nic.Name} {f.Address}"));
		if (ids != namedFor) { names = ConnectionNames(); namedFor = ids; }
		return found.Select(f => new Link(f.Nic.Name, names.GetValueOrDefault(f.Nic.Name, f.Nic.Name), f.Address, f.Gateway))
			.OrderBy(l => l.Id).ToArray();
	}

	static bool V4(IPAddress a) => a.AddressFamily == AddressFamily.InterNetwork && !a.Equals(IPAddress.Any);

	static bool Physical(NetworkInterface n)
	{
		if (OperatingSystem.IsLinux()) return Directory.Exists($"/sys/class/net/{n.Name}/device");
		return n.NetworkInterfaceType is NetworkInterfaceType.Ethernet or NetworkInterfaceType.Wireless80211
			&& !new[] { "Virtual", "Hyper-V", "VPN", "TAP-" }.Any(w => n.Description.Contains(w, StringComparison.OrdinalIgnoreCase));
	}

	// interface -> the name the system gives the connection (usually the Wi-Fi name)
	static Dictionary<string, string> ConnectionNames()
	{
		var map = new Dictionary<string, string>();
		var (program, args) = OperatingSystem.IsWindows()
			? ("powershell", new[] { "-NoProfile", "-Command",
				"[Console]::OutputEncoding=[Text.Encoding]::UTF8; Get-NetConnectionProfile | % { $_.InterfaceAlias + \"`t\" + $_.Name }" })
			: ("nmcli", new[] { "-t", "-f", "DEVICE,NAME", "connection", "show", "--active" });
		try
		{
			var info = new ProcessStartInfo(program) { RedirectStandardOutput = true, CreateNoWindow = true, StandardOutputEncoding = Encoding.UTF8 };
			foreach (var a in args) info.ArgumentList.Add(a);
			using var p = Process.Start(info);
			var output = p.StandardOutput.ReadToEndAsync();
			if (!p.WaitForExit(5000)) { p.Kill(); return map; }
			char split = OperatingSystem.IsWindows() ? '\t' : ':';
			foreach (var line in output.Result.Split('\n'))
			{
				var part = line.TrimEnd('\r').Split(split, 2);
				if (part.Length == 2) map[part[0]] = part[1].Replace("\\:", ":").Replace("\\\\", "\\");
			}
		}
		catch (Exception e) { GD.Print($"connection names: {e.Message}"); }
		return map;
	}

	// .NET sees little of the network on Android, so ask the system
	static Link[] Android()
	{
		var context = Engine.GetSingleton("AndroidRuntime").Call("getApplicationContext").AsGodotObject();
		var manager = context.Call("getSystemService", "connectivity").AsGodotObject();
		var links = new List<Link>();
		foreach (var item in manager.Call("getAllNetworks").AsGodotArray())
		{
			var network = item.AsGodotObject();
			var can = manager.Call("getNetworkCapabilities", network).AsGodotObject();
			var props = manager.Call("getLinkProperties", network).AsGodotObject();
			if (can == null || props == null) continue;
			bool wifi = can.Call("hasTransport", 1).AsBool(), wired = can.Call("hasTransport", 3).AsBool();
			if (!(wifi || wired) || can.Call("hasTransport", 4).AsBool()) continue; // 4 = VPN

			IPAddress Parse(GodotObject inet) =>
				inet != null && IPAddress.TryParse(inet.Call("getHostAddress").AsString(), out var ip) && V4(ip) ? ip : null;
			IEnumerable<GodotObject> Each(string method)
			{
				var list = props.Call(method).AsGodotObject();
				for (int i = 0, n = list.Call("size").AsInt32(); i < n; i++) yield return list.Call("get", i).AsGodotObject();
			}
			var address = Each("getLinkAddresses").Select(a => Parse(a.Call("getAddress").AsGodotObject())).FirstOrDefault(a => a != null);
			if (address == null) continue;
			var gateway = Each("getRoutes").Where(r => r.Call("isDefaultRoute").AsBool())
				.Select(r => Parse(r.Call("getGateway").AsGodotObject())).FirstOrDefault(a => a != null);
			var id = props.Call("getInterfaceName").AsString();
			// the Wi-Fi name would need the location permission
			links.Add(new Link(id, $"{(wifi ? "Wi-Fi" : "Wired")} ({id})", address, gateway, network.Call("getNetworkHandle").AsInt64()));
		}
		return links.OrderBy(l => l.Id).ToArray();
	}
}
