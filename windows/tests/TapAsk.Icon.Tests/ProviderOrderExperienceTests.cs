using System.Reflection;
using System.Runtime.ExceptionServices;
using TapAsk;
using TapAsk.Core;
using Xunit;

namespace TapAsk.WindowsTests;

[Collection("Desktop UI")]
public class ProviderOrderExperienceTests
{
    private static readonly Provider[] Providers =
    [
        new("a", "Alpha", new Uri("https://a.example/"), ["a.example"]),
        new("b", "Beta", new Uri("https://b.example/"), ["b.example"]),
        new("c", "Gamma", new Uri("https://c.example/"), ["c.example"])
    ];

    [Fact]
    public void ShortcutLabelsFollowTheDraftWhenMovedWithKeyboard()
    {
        RunOnSta(() =>
        {
            using var form = new ProviderOrderForm(Providers, Providers);
            var list = (ListBox)typeof(ProviderOrderForm).GetField("list", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(form)!;
            Assert.Equal("Ctrl+1    Alpha", list.GetItemText(list.Items[0]));
            list.SelectedIndex = 0;
            RaiseControlEvent(list, "OnKeyDown", new KeyEventArgs(Keys.Alt | Keys.Down));
            Assert.Equal(new[] { "b", "a", "c" }, form.OrderedProviders.Select(p => p.Id));
            Assert.Equal("Ctrl+1    Beta", list.GetItemText(list.Items[0]));
            Assert.Equal("Ctrl+2    Alpha", list.GetItemText(list.Items[1]));
            Assert.Equal(1, list.SelectedIndex);
        });
    }

    [Fact]
    public void DragIndicatorAndDropShareTheSameInsertionPoint()
    {
        RunOnSta(() =>
        {
            using var form = new ProviderOrderForm(Providers, Providers);
            var list = Assert.IsType<ProviderOrderList>(typeof(ProviderOrderForm)
                .GetField("list", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(form));
            _ = form.Handle;
            _ = list.Handle;
            var data = new DataObject();
            data.SetData(typeof(Provider), Providers[0]);
            var last = list.GetItemRectangle(2);
            var point = list.PointToScreen(new Point(last.Left + 4, last.Bottom - 1));
            var over = new DragEventArgs(data, 0, point.X, point.Y, DragDropEffects.Move, DragDropEffects.None);
            RaiseControlEvent(list, "OnDragOver", over);
            Assert.Equal(DragDropEffects.Move, over.Effect);
            Assert.Equal(3, typeof(ProviderOrderList).GetField("insertion", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(list));
            var drop = new DragEventArgs(data, 0, point.X, point.Y, DragDropEffects.Move, DragDropEffects.Move);
            RaiseControlEvent(list, "OnDragDrop", drop);
            Assert.Equal(new[] { "b", "c", "a" }, form.OrderedProviders.Select(p => p.Id));
            Assert.Equal("Ctrl+3    Alpha", list.GetItemText(list.Items[2]));
            Assert.Null(typeof(ProviderOrderList).GetField("insertion", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(list));

            var first = list.GetItemRectangle(0);
            Assert.Equal(0, list.InsertionAt(new Point(first.Left + 4, first.Top + 1)));
            Assert.Equal(1, list.InsertionAt(new Point(first.Left + 4, first.Bottom - 1)));
        });
    }

    private static void RaiseControlEvent(Control control, string name, EventArgs args) =>
        typeof(Control).GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(control, [args]);

    private static void RunOnSta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() => { try { action(); } catch (Exception ex) { failure = ex; } });
        thread.IsBackground = true;
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(10)), "Provider order interaction did not complete.");
        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
    }
}
