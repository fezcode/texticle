using System.Text.Json;
using Microsoft.UI.Xaml.Controls;

namespace Texticle;

public sealed partial class MainWindow
{
    // What each menu item does, so a click arriving from Hisashi's menu bar runs the same command as a click here.
    private readonly Dictionary<MenuFlyoutItemBase, Func<Task>> menuActions = [];
    private readonly Dictionary<string, Func<Task>> hoswlActions = [];
    private HoswlClient? hoswl;
    private bool hisashiMenus = true;

    private void ConfigureHoswl()
    {
        hoswl = new HoswlClient(id => DispatcherQueue.TryEnqueue(async () =>
        {
            // Only ids this window published map to anything; an unknown id is ignored.
            if (hoswlActions.TryGetValue(id, out var action)) await Run(action);
        }));
        hoswl.ConnectionChanged += connected => DispatcherQueue.TryEnqueue(() => { hisashiConnected = connected; UpdateMenuBar(); });
        PublishMenus();
        hoswl.SetEnabled(hisashiMenus);
    }

    /// <summary>Sends the current menu tree. Ids are the label path, so they stay put when items are added or removed.</summary>
    private void PublishMenus()
    {
        if (hoswl == null) return;
        hoswlActions.Clear();
        var used = new HashSet<string>(StringComparer.Ordinal);
        int count = 0;
        string Unique(string id)
        {
            string candidate = id;
            for (int n = 2; !used.Add(candidate); n++) candidate = $"{id}#{n}";
            return candidate;
        }
        List<object> Items(IList<MenuFlyoutItemBase> items, string path)
        {
            var list = new List<object>();
            foreach (var entry in items)
            {
                if (count >= 500) break;
                if (entry is MenuFlyoutSeparator) { list.Add(new Dictionary<string, object> { ["sep"] = true }); continue; }
                if (entry is MenuFlyoutSubItem sub)
                {
                    string subId = Unique(path + "/" + sub.Text);
                    count++;
                    var children = Items(sub.Items, subId);
                    if (children.Count > 0) list.Add(new Dictionary<string, object> { ["id"] = subId, ["label"] = sub.Text, ["items"] = children });
                    continue;
                }
                if (entry is not MenuFlyoutItem item) continue;
                string id = Unique(path + "/" + item.Text);
                count++;
                var row = new Dictionary<string, object> { ["id"] = id, ["label"] = item.Text };
                if (!string.IsNullOrEmpty(item.KeyboardAcceleratorTextOverride)) row["key"] = item.KeyboardAcceleratorTextOverride;
                if (item is ToggleMenuFlyoutItem toggle) row["check"] = toggle.IsChecked;
                if (item.IsEnabled && menuActions.TryGetValue(item, out var action)) hoswlActions[id] = action;
                else row["enabled"] = false;
                list.Add(row);
            }
            return list;
        }
        var menus = new List<object>();
        foreach (var entry in Menus.Items)
        {
            string id = Unique(entry.Title);
            menus.Add(new Dictionary<string, object> { ["id"] = id, ["label"] = entry.Title, ["items"] = Items(entry.Items, id) });
        }
        hoswl.SetMenus(JsonSerializer.Serialize(menus));
    }
}
