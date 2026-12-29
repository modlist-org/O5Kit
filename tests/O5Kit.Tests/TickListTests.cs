// SPDX-License-Identifier: LGPL-3.0-or-later

using O5Kit.Core;

namespace O5Kit.Tests;

/// <summary>Swap-remove tick list: every live item is visited exactly once per pass, whatever a visit does.</summary>
internal static class TickListTests {
    private sealed class Item : IO5TickSlot {
        public int TickIndex { get; set; } = -1;
        public int Visits;
    }

    public static void Run() {
        var list = new O5TickList<Item>();
        var items = new Item[10];
        for (int i = 0; i < items.Length; i++) {
            items[i] = new Item();
            list.Add(items[i]);
        }
        list.Add(items[3]);
        T.Eq(10, list.Count, "adding twice keeps one entry");

        list.Remove(items[2]);
        list.Remove(items[2]);
        list.Remove(items[9]);
        T.Eq(8, list.Count, "removing twice drops one entry");
        CheckIndices(list, "indices after swap-remove");

        // Remove self, an earlier, and a later item, and add one, all while iterating.
        var added = new Item();
        list.ForEach(item => {
            item.Visits++;
            if (item == items[4]) {
                list.Remove(items[4]);
                list.Remove(items[0]);
                list.Remove(items[7]);
                list.Add(added);
            }
        });
        int[] expected = [1, 1, 0, 1, 1, 1, 1, 0, 1, 0];
        bool ok = true;
        for (int i = 0; i < items.Length; i++) {
            ok &= items[i].Visits == expected[i];
        }
        T.Check(ok && added.Visits == 1, "removal during a pass neither skips nor repeats items",
            string.Join(",", items.Select(x => x.Visits)));
        T.Eq(6, list.Count, "holes are closed after the pass");
        CheckIndices(list, "indices after closing holes");

        try {
            list.ForEach(item => {
                list.Remove(item);
                throw new InvalidOperationException();
            });
        } catch (InvalidOperationException) {
        }
        T.Eq(5, list.Count, "holes are closed after a throwing visit");
        CheckIndices(list, "indices after a throwing visit");
    }

    private static void CheckIndices(O5TickList<Item> list, string name) {
        bool ok = true;
        for (int i = 0; i < list.Count; i++) {
            ok &= list[i]?.TickIndex == i;
        }
        T.Check(ok, name);
    }
}
