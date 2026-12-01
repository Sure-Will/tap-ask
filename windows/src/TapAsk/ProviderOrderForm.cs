using TapAsk.Core;

namespace TapAsk;

internal sealed class ProviderOrderForm : Form
{
    private readonly Provider[] defaults;
    private readonly ProviderOrderList list = new() { Dock = DockStyle.Fill, AllowDrop = true, IntegralHeight = false };
    private Point dragStart;

    public Provider[] OrderedProviders => list.Items.Cast<Provider>().ToArray();

    public ProviderOrderForm(Provider[] defaults, Provider[] ordered)
    {
        this.defaults = defaults;
        Text = "服务商排序";
        ClientSize = new Size(360, 240);
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MinimizeBox = MaximizeBox = false;
        ShowInTaskbar = false;
        TopMost = true;
        list.Items.AddRange(ordered);
        var help = new Label { Dock = DockStyle.Top, Height = 36, Text = "拖动调整顺序，也可用 Alt+↑ / Alt+↓", TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(8, 0, 0, 0) };
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 48, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(4) };
        var ok = new Button { Text = "保存", DialogResult = DialogResult.OK, AutoSize = true };
        var cancel = new Button { Text = "取消", DialogResult = DialogResult.Cancel, AutoSize = true };
        var reset = new Button { Text = "恢复默认", AutoSize = true };
        ok.Click += (_, _) => { DialogResult = DialogResult.OK; Close(); };
        cancel.Click += (_, _) => { DialogResult = DialogResult.Cancel; Close(); };
        reset.Click += (_, _) => { list.Items.Clear(); list.Items.AddRange(this.defaults); list.SelectedIndex = 0; };
        buttons.Controls.AddRange([ok, cancel, reset]);
        Controls.Add(list); Controls.Add(help); Controls.Add(buttons);
        AcceptButton = ok; CancelButton = cancel;
        list.KeyDown += (_, e) =>
        {
            if (e.Alt && e.KeyCode is Keys.Up or Keys.Down && list.SelectedIndex >= 0)
            {
                int index = list.SelectedIndex;
                int target = Math.Clamp(index + (e.KeyCode == Keys.Up ? -1 : 1), 0, list.Items.Count - 1);
                MoveItem(index, target > index ? target + 1 : target);
                e.Handled = e.SuppressKeyPress = true;
            }
        };
        list.MouseDown += (_, e) => { dragStart = e.Location; int index = list.IndexFromPoint(e.Location); if (index >= 0) list.SelectedIndex = index; };
        list.MouseMove += (_, e) =>
        {
            if (e.Button == MouseButtons.Left && list.SelectedIndex >= 0 &&
                (Math.Abs(e.X - dragStart.X) > SystemInformation.DragSize.Width / 2 || Math.Abs(e.Y - dragStart.Y) > SystemInformation.DragSize.Height / 2))
            {
                list.DoDragDrop(list.SelectedItem!, DragDropEffects.Move);
                list.ShowInsertion(null);
            }
        };
        list.DragOver += (_, e) =>
        {
            var dragged = e.Data?.GetData(typeof(Provider)) as Provider;
            if (dragged is null || list.Items.IndexOf(dragged) < 0)
            {
                e.Effect = DragDropEffects.None;
                list.ShowInsertion(null);
                return;
            }
            e.Effect = DragDropEffects.Move;
            list.ShowInsertion(list.InsertionAt(list.PointToClient(new Point(e.X, e.Y))));
        };
        list.DragLeave += (_, _) => list.ShowInsertion(null);
        list.DragDrop += (_, e) =>
        {
            list.ShowInsertion(null);
            if (e.Data?.GetData(typeof(Provider)) is Provider dragged)
                MoveItem(list.Items.IndexOf(dragged), list.InsertionAt(list.PointToClient(new Point(e.X, e.Y))));
        };
        if (list.Items.Count > 0) list.SelectedIndex = 0;
    }

    private void MoveItem(int from, int to)
    {
        if (from < 0) return;
        var ids = ProviderOrder.Moving(OrderedProviders.Select(p => p.Id).ToArray(), from, to);
        var ordered = ProviderOrder.Ordered(OrderedProviders, ids);
        var selected = ordered.First(p => p.Id == ids[to > from ? to - 1 : to]);
        list.Items.Clear(); list.Items.AddRange(ordered); list.SelectedItem = selected;
    }
}

// Owner-draw preserves the native list selection while drawing an insertion line inside a row.
internal sealed class ProviderOrderList : ListBox
{
    private int? insertion;

    public ProviderOrderList()
    {
        DrawMode = DrawMode.OwnerDrawFixed;
        DisplayMember = nameof(Provider.Name);
        FormattingEnabled = true;
        Format += (_, e) =>
        {
            if (e.ListItem is not Provider provider) return;
            int index = Items.IndexOf(provider);
            e.Value = index is >= 0 and < 6 ? $"Ctrl+{index + 1}    {provider.Name}" : provider.Name;
        };
        UpdateItemHeight();
    }

    internal int InsertionAt(Point point)
    {
        int index = IndexFromPoint(point);
        if (index < 0) return point.Y < 0 ? 0 : Items.Count;
        var bounds = GetItemRectangle(index);
        return point.Y < bounds.Top + bounds.Height / 2 ? index : index + 1;
    }

    internal void ShowInsertion(int? index)
    {
        if (insertion == index) return;
        insertion = index;
        Invalidate();
    }

    protected override void OnDrawItem(DrawItemEventArgs e)
    {
        base.OnDrawItem(e);
        if (e.Index < 0 || e.Index >= Items.Count) return;
        e.DrawBackground();
        var bounds = e.Bounds;
        bounds.Inflate(-(int)Math.Round(7 * DeviceDpi / 96f), 0);
        TextRenderer.DrawText(e.Graphics, GetItemText(Items[e.Index]), e.Font, bounds, e.ForeColor,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        e.DrawFocusRectangle();
        if (insertion == e.Index || (insertion == Items.Count && e.Index == Items.Count - 1))
        {
            int thickness = Math.Max(2, (int)Math.Round(2 * DeviceDpi / 96f));
            int y = insertion == e.Index ? e.Bounds.Top : e.Bounds.Bottom - thickness;
            var color = (e.State & DrawItemState.Selected) != 0 ? SystemColors.HighlightText : SystemColors.Highlight;
            using var brush = new SolidBrush(color);
            e.Graphics.FillRectangle(brush, e.Bounds.Left, y, e.Bounds.Width, thickness);
        }
    }

    protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); UpdateItemHeight(); }
    protected override void OnDpiChangedAfterParent(EventArgs e) { base.OnDpiChangedAfterParent(e); UpdateItemHeight(); }

    private void UpdateItemHeight()
    {
        float scale = DeviceDpi / 96f;
        ItemHeight = Math.Max(Font.Height + (int)Math.Round(8 * scale), (int)Math.Round(22 * scale));
    }
}
