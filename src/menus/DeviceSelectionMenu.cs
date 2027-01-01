using Godot;
using System;
using System.Collections.Generic;
using System.Linq;

public partial class DeviceSelectionMenu : Control
{
	public Action<Device> Picked;
	public Func<bool> Blocked; // a dialog is up
	public Device Selected { get; private set; }

	int textSize = 26;  // of the button label and its checkmark
	DeviceScanner scanner;
	Control usbList, singleList, multiList;
	Node networkTemplate;
	Button buttonTemplate;
	Label placeholder;
	Texture2D check;
	string built = "", focusKey;
	readonly Dictionary<string, Button> buttons = new();

	public override void _Ready()
	{
		const string root = "ScrollContainer/VBoxContainer/";
		usbList = GetNode<Control>(root + "usb_device_list");
		singleList = GetNode<Control>(root + "device_list_single_network");
		multiList = GetNode<Control>(root + "device_list_multi_networks");

		// in the middle of the screen while the list is shorter than it
		GetNode<Control>(root.TrimEnd('/')).SizeFlagsVertical = SizeFlags.Expand | SizeFlags.ShrinkCenter;

		// the nodes in the scene serve as templates
		buttonTemplate = (Button)usbList.GetNode<Button>("device_button").Duplicate();
		networkTemplate = multiList.GetNode("wifi_network").Duplicate();
		placeholder = (Label)usbList.GetNode<Label>("no_devices").Duplicate();
		buttonTemplate.AddThemeFontSizeOverride("font_size", textSize);
		buttonTemplate.ClipText = true; // a long name must not widen its column
		Clear(usbList); Clear(singleList); Clear(multiList);

		MakeCheck();

		scanner = new DeviceScanner();
		Rebuild(scanner.Latest);
	}

	void MakeCheck()
	{
		var image = new Image();
		image.LoadSvgFromString($"<svg xmlns='http://www.w3.org/2000/svg' width='{textSize}' height='{textSize}' viewBox='0 0 28 28'>"
			+ "<path d='M3 15l8 8L25 5' fill='none' stroke='white' stroke-width='4'/></svg>");
		check = ImageTexture.CreateFromImage(image);
	}

	// the menu text size: headings are twice as big, everything else is the same
	public void SetTextSize(int size)
	{
		textSize = size;
		buttonTemplate.AddThemeFontSizeOverride("font_size", size);
		foreach (var path in new[] { "HBoxContainer/Label", "Label" })
			Resize(GetNode<Label>("ScrollContainer/VBoxContainer/" + path), size * 2);
		MakeCheck();
		built = "";
		if (Visible) Rebuild(scanner.Latest);
	}

	// LabelSettings win over theme overrides, so the size goes into a copy of them
	static void Resize(Label label, int size)
	{
		if (label.LabelSettings is not { } shared) { label.AddThemeFontSizeOverride("font_size", size); return; }
		var own = (LabelSettings)shared.Duplicate();
		own.FontSize = size;
		label.LabelSettings = own;
	}

	public override void _ExitTree()
	{
		scanner.Stop();
		buttonTemplate.Free(); networkTemplate.Free(); placeholder.Free();
	}

	public void Open()
	{
		Show();
		focusKey = Selected?.Key;
		scanner.Active = true;
		built = "";
	}

	public void Close()
	{
		Hide();
		scanner.Active = false;
		GetViewport().GuiReleaseFocus();
	}

	// A, when the focused button has not taken the press itself
	public void Accept()
	{
		if (GetViewport().GuiGetFocusOwner() is Button b) b.EmitSignal(BaseButton.SignalName.Pressed);
	}

	public override void _Process(double delta)
	{
		if (!Visible) return;
		// at most 720 px wide, in the middle
		var scroll = GetNode<Control>("ScrollContainer");
		float half = Math.Min(Size.X, 720 / Main.Shrink) / 2;
		(scroll.AnchorLeft, scroll.AnchorRight, scroll.OffsetLeft, scroll.OffsetRight) = (0.5f, 0.5f, -half, half);

		var scan = scanner.Latest;
		var signature = string.Join("|", scan.Usb.Concat(scan.Network).Select(d => d.Key + d.Name))
			+ string.Join("|", scan.Links.Select(l => l.Id + l.Name)) + string.Join("|", scan.Errors.Values) + scan.Done;
		if (signature != built) { built = signature; Rebuild(scan); }

		// while a dialog is up, A belongs to it
		var owner = GetViewport().GuiGetFocusOwner();
		if (Blocked?.Invoke() == true) { if (owner != null && IsAncestorOf(owner)) owner.ReleaseFocus(); }
		else if (owner == null && buttons.Count > 0)
			(focusKey != null && buttons.TryGetValue(focusKey, out var b) ? b : buttons.Values.First()).GrabFocus();
	}

	static void Clear(Node list)
	{
		foreach (var child in list.GetChildren()) { list.RemoveChild(child); child.QueueFree(); }
	}

	void Rebuild(Scan scan)
	{
		Clear(usbList); Clear(singleList); Clear(multiList);
		buttons.Clear();

		// the camera in use is not scanned, so it is added back
		var usb = scan.Usb.ToList();
		var network = scan.Network.ToList();
		if (Selected is { Link: not null } && network.All(d => d.Key != Selected.Key)) network.Add(Selected);

		Fill(usbList, usb, "(no devices detected)");
		var searching = scan.Done ? "(no devices detected)" : "(searching; no devices detected yet)";
		bool multi = scan.Links.Length > 1;
		singleList.Visible = !multi;
		multiList.Visible = multi;
		if (!multi)
		{
			var link = scan.Links.FirstOrDefault();
			Fill(singleList, network, link == null ? (scan.Done ? "(no network connection)" : searching)
				: scan.Errors.GetValueOrDefault(link.Id, searching));
		}
		else foreach (var link in scan.Links)
		{
			var row = (Control)networkTemplate.Duplicate();
			multiList.AddChild(row);
			row.AddThemeConstantOverride("separation", 24);
			// two columns of the same width
			foreach (var column in new[] { "VBoxContainer", "network_devices" })
			{
				var c = row.GetNode<Control>(column);
				c.SizeFlagsHorizontal = SizeFlags.ExpandFill;
				c.SizeFlagsStretchRatio = 1;
				c.CustomMinimumSize = Vector2.Zero;
			}
			var name = row.GetNode<Label>("VBoxContainer/wifi_network_name");
			name.Text = link.Name;
			Resize(name, textSize);
			name.CustomMinimumSize = new Vector2(0, ButtonHeight);
			name.HorizontalAlignment = HorizontalAlignment.Right;
			name.AutowrapMode = TextServer.AutowrapMode.WordSmart;
			Fill(row.GetNode<Control>("network_devices"), network.Where(d => d.Link == link.Id).ToList(),
				scan.Errors.GetValueOrDefault(link.Id, searching));
		}
	}

	float ButtonHeight => buttonTemplate.CustomMinimumSize.Y;

	void Fill(Control list, List<Device> devices, string empty)
	{
		Clear(list); // a copied row still has the template nodes
		if (devices.Count == 0)
		{
			var label = (Label)placeholder.Duplicate();
			label.Text = empty;
			Resize(label, textSize);
			label.Visible = true;
			label.CustomMinimumSize = new Vector2(0, ButtonHeight);
			label.VerticalAlignment = VerticalAlignment.Center;
			list.AddChild(label);
		}
		foreach (var device in devices)
		{
			var button = (Button)buttonTemplate.Duplicate();
			button.Text = device.Name;
			button.Icon = device.Key == Selected?.Key ? check : null;
			button.FocusEntered += () => focusKey = device.Key;
			button.Pressed += () =>
			{
				bool changed = device.Key != Selected?.Key;
				Selected = device;
				scanner.InUse = device.Key;
				Close();
				if (changed) Picked?.Invoke(device);
			};
			list.AddChild(button);
			buttons[device.Key] = button;
		}
	}
}
