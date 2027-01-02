using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

// Link is null for USB
public record Device(string Key, string Name, string Link, Func<ITransport> Open);
public record Scan(Device[] Usb, Link[] Links, Device[] Network, Dictionary<string, string> Errors, bool Done);

public class DeviceScanner
{
	public volatile Scan Latest = new([], [], [], new(), false);
	public volatile bool Active = true;
	public volatile string InUse; // key of the camera in use: it is left alone
	volatile bool running = true;

	// Cameras that have been greeted. The connection is kept and handed over when the
	// camera is picked: closing it would make the camera switch its Wi-Fi off.
	readonly Dictionary<string, (WiFi Io, Device Device)> held = new();
	readonly object gate = new();

	public DeviceScanner() => new Thread(Run) { IsBackground = true }.Start();

	public void Stop() => running = false;

	void Run()
	{
		while (running)
		{
			if (Active)
			{
				try { Round(); }
				catch (Exception e) { GD.PrintErr($"device scan: {e.Message}"); }
			}
			Thread.Sleep(Active ? 2000 : 200);
		}
	}

	void Round()
	{
		var usb = Usb.List().Select(u => new Device($"usb:{u.Bus}:{u.Address}", "Nikon Z50", null,
			() =>
			{
				try { return Wpd.OpenCamera(u.Bus, u.Address); }
				catch (System.IO.IOException) { return Wpd.OpenCamera(); } // plugged in again: new address
			})).ToArray();
		// cameras that Windows' driver holds; libusb sees those too but may not open them
		var windows = Wpd.List().Select(id => new Device("wpd:" + id, "Nikon Z50", null, () => new Wpd(id))).ToArray();
		if (windows.Length > 0) usb = windows;
		var links = Link.List();
		var errors = new Dictionary<string, string>();

		// drop the ones that are gone
		lock (gate)
			foreach (var (key, h) in held.ToList())
				if (!Alive(h.Io) || links.All(l => l.Id != h.Device.Link)) { h.Io.Dispose(); held.Remove(key); }
		Publish(usb, links, errors, Latest.Done);

		// the gateway first (on the camera's own Wi-Fi the camera is the router), then the subnet
		var tries = new List<Task<(Link Link, string Host, TcpClient Client)>>();
		foreach (var link in links)
		{
			var a = link.Address.ToString();
			var prefix = a[..a.LastIndexOf('.')];
			var gateway = link.Gateway?.ToString();
			var hosts = Enumerable.Range(1, 254).Select(n => $"{prefix}.{n}").Where(h => h != gateway && h != a);
			if (gateway != null) hosts = hosts.Prepend(gateway);
			foreach (var host in hosts)
			{
				var key = $"{link.Id}:{host}";
				lock (gate) if (key == InUse || held.ContainsKey(key)) continue;
				tries.Add(Reach(link, host, host == gateway ? 1500 : 600));
			}
		}
		foreach (var (link, host, client) in Task.WhenAll(tries).Result)
		{
			if (client == null) continue;
			if (!running || !Active) { client.Dispose(); continue; }
			try
			{
				var io = new WiFi(host, client, link);
				var key = $"{link.Id}:{host}";
				var device = new Device(key, io.Name == "" ? host : io.Name, link.Id, () => Take(key, link.Id, host));
				lock (gate) held[key] = (io, device);
				Publish(usb, links, errors, Latest.Done);
			}
			catch (Exception e) { errors[link.Id] = $"{host}: {e.Message}"; }
		}
		Publish(usb, links, errors, true);
	}

	void Publish(Device[] usb, Link[] links, Dictionary<string, string> errors, bool done)
	{
		lock (gate) Latest = new(usb, links, held.Values.Select(h => h.Device).OrderBy(d => d.Key).ToArray(), new(errors), done);
	}

	static async Task<(Link, string, TcpClient)> Reach(Link link, string host, int ms)
	{
		TcpClient c = null;
		try
		{
			c = link.NewClient();
			await c.ConnectAsync(host, 15740).WaitAsync(TimeSpan.FromMilliseconds(ms));
			return (link, host, c);
		}
		catch { c?.Dispose(); return (link, host, null); }
	}

	static bool Alive(WiFi io)
	{
		try { io.Transact(0x1001, []); return true; } // GetDeviceInfo
		catch { return false; }
	}

	// the held connection the first time, a new one after it was lost
	ITransport Take(string key, string linkId, string host)
	{
		lock (gate)
			if (held.Remove(key, out var h))
			{
				if (Alive(h.Io)) return h.Io;
				h.Io.Dispose();
			}
		var link = Link.List().FirstOrDefault(l => l.Id == linkId)
			?? throw new System.IO.IOException("the camera's network is gone");
		return new WiFi(host, null, link);
	}
}
