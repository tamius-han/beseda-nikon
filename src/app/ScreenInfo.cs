using Godot;
using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;

public static class ScreenInfo
{
	static bool? large;
	// more than 14"; the margin covers sizes being reported in whole centimetres
	public static bool Large => large ??= Detect() > 14.2;

	static float? desktop;
	static float logged;
	// the system's display scale factor: 1 = 100%, 1.5 = 150%
	public static float Scale(int screen)
	{
		float scale = Find(screen);
		// always said once, whichever way it was found
		if (scale != logged) GD.Print($"display scale: {logged = scale:0.00} ({DisplayServer.GetName()})");
		return scale;
	}

	static float Find(int screen)
	{
		if (OperatingSystem.IsWindows()) return Math.Max(1, DisplayServer.ScreenGetDpi(screen) / 96f);
		float reported = DisplayServer.ScreenGetScale(screen); // macOS, Android, native Wayland
		if (OperatingSystem.IsLinux() && reported <= 1) reported = desktop ??= LinuxScale();
		return Math.Max(1, reported);
	}

	// under X11 Godot always reports 1, so ask what the desktop environment has set
	static float LinuxScale()
	{
		float found = 1;
		void Take(string text, float unit)
		{
			if (float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var v)) found = Math.Max(found, v / unit);
		}
		Take(System.Environment.GetEnvironmentVariable("GDK_SCALE"), 1);
		Take(System.Environment.GetEnvironmentVariable("QT_SCALE_FACTOR"), 1);
		try // KDE, GNOME and others put the scale here as a font density
		{
			var info = new ProcessStartInfo("xrdb", "-query") { RedirectStandardOutput = true };
			using var p = Process.Start(info);
			var output = p.StandardOutput.ReadToEndAsync();
			if (p.WaitForExit(3000))
				foreach (var line in output.Result.Split('\n'))
					if (line.StartsWith("Xft.dpi:")) Take(line[8..].Trim(), 96);
		}
		catch (Exception e)
		{
			GD.Print($"display scale: {e.Message}");
			Take($"{DisplayServer.ScreenGetDpi()}", 96); // Godot reads Xft.dpi itself
		}
		return found;
	}

	// diagonal of the biggest monitor, in inches
	static double Detect()
	{
		double found = 0;
		try
		{
			if (OperatingSystem.IsLinux()) found = Linux();
			else if (OperatingSystem.IsWindows()) found = Windows();
		}
		catch (Exception e) { GD.Print($"screen size: {e.Message}"); }
		if (found <= 0) // work it out from the pixel density
			for (int i = 0; i < DisplayServer.GetScreenCount(); i++)
				found = Math.Max(found, ((Vector2)DisplayServer.ScreenGetSize(i)).Length() / Math.Max(1, DisplayServer.ScreenGetDpi(i)));
		GD.Print($"largest screen: {found:0.0} in");
		return found;
	}

	static double Inches(double widthCm, double heightCm) => Math.Sqrt(widthCm * widthCm + heightCm * heightCm) / 2.54;

	// the monitors' own description (EDID): bytes 21 and 22 are the size in cm
	static double Linux() => Directory.GetDirectories("/sys/class/drm")
		.Select(d => Path.Combine(d, "edid")).Where(File.Exists)
		.Select(File.ReadAllBytes).Where(b => b.Length > 22)
		.Select(b => Inches(b[21], b[22])).DefaultIfEmpty(0).Max();

	static double Windows()
	{
		var info = new ProcessStartInfo("powershell") { RedirectStandardOutput = true, CreateNoWindow = true };
		foreach (var a in new[] { "-NoProfile", "-Command",
			"Get-CimInstance -Namespace root\\wmi WmiMonitorBasicDisplayParams | % { \"$($_.MaxHorizontalImageSize) $($_.MaxVerticalImageSize)\" }" })
			info.ArgumentList.Add(a);
		using var p = Process.Start(info);
		var output = p.StandardOutput.ReadToEndAsync();
		if (!p.WaitForExit(5000)) { p.Kill(); return 0; }
		return output.Result.Split('\n').Select(l => l.Trim().Split(' ')).Where(s => s.Length == 2)
			.Select(s => Inches(double.Parse(s[0]), double.Parse(s[1]))).DefaultIfEmpty(0).Max();
	}
}
