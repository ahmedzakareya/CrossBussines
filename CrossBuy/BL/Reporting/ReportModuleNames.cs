using System;
using System.Collections.Generic;

namespace CrossBuy.BL.Reporting
{
    // The display name of a dataset's Module code, in the reader's language. A dataset declares a CODE
    // ("Hospital"); the screen shows a NAME («المستشفى»). Report Studio and the report viewer read this one
    // map, so a module never has two Arabic names, and an Arabic screen never shows the raw English code.
    public static class ReportModuleNames
    {
        private static readonly Dictionary<string, (string Ar, string En)> Names = new(StringComparer.OrdinalIgnoreCase)
        {
            ["Accounting"] = ("المحاسبة", "Accounting"), ["Admin"] = ("الإدارة", "Administration"),
            ["Hospital"] = ("المستشفى", "Hospital"), ["Hr"] = ("الموارد البشرية", "Human resources"),
            ["Inventory"] = ("المخزون", "Inventory"), ["Trade"] = ("المشتريات والمبيعات", "Purchasing & sales"),
            ["Purchasing"] = ("المشتريات", "Purchasing"), ["Sales"] = ("المبيعات", "Sales"),
            ["Crm"] = ("إدارة العلاقات", "Customer relations"), ["Projects"] = ("المشاريع", "Projects"),
            ["Work"] = ("المهام والأعمال", "Work"), ["Hyper"] = ("هايبر ماركت", "Hypermarket"),
            ["Platform"] = ("المنصة", "Platform"), ["Manufacturing"] = ("التصنيع", "Manufacturing"),
        };

        // An unknown code comes back as itself: a new module still shows something, and the gap is visible.
        public static string Of(string? code, bool arabic) =>
            code is { Length: > 0 } && Names.TryGetValue(code, out var n) ? (arabic ? n.Ar : n.En) : code ?? "";
    }
}
