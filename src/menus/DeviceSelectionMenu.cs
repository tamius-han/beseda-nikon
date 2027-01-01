using Godot;
using System;
using System.Collections.Generic;
using System.Linq;

public partial class DeviceSelectionMenu : Control
{
	public Action<Device> Picked;
	public Func<bool> Blocked; // a dialog is up
	public Device Selected { get; private set; }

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

		// the nodes in the scene serve as templates
		buttonTemplate = (Button)usbList.GetNode<Button>("device_button").Duplicate();
		networkTemplate = multiList.GetNode("wifi_network").Duplicate();
		placeholder = (Label)usbList.GetNode<Label>("no_devices").Duplicate();
		Clear(usbList); Clear(singleList); Clear(multiList);

		var image = new Image();
		image.LoadSvgFromString("<svg xmlns='http://www.w3.org/2000/svg' width='28' height='28'>"
			+ "<path d='M4 15l7 7L24 7' fill='none' stroke='white' stroke-width='4'/></svg>");
		check = ImageTexture.CreateFromImage(image);

		scanner = new DeviceScanner();
		Rebuild(scanner.Latest);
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
			var name = row.GetNode<Label>("VBoxContainer/wifi_network_name");
			name.Text = link.Name;
			name.CustomMinimumSize = new Vector2(280, ButtonHeight);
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
