namespace CrossBuy.BL
{
    // Canonical catalog for notification "Type" strings + their presentation (category/icon/priority) and a
    // CENTRAL click-through URL resolver. Producers pass only (type, refId); NotificationService fills
    // Category/Icon/Priority/Url from here, so no producer needs editing. Recognizes BOTH the canonical
    // constants and the real ad-hoc strings already emitted across the 12 producer services.
    public static class NotificationTypes
    {
        // ----- HR / Leave / Requests -----
        public const string LeaveSubmitted = "leave_submitted";
        public const string LeaveApproved = "leave_approved";
        public const string LeaveRejected = "leave_rejected";
        public const string DocExpiry = "hr_expiry";
        // ----- Sales / Receivables -----
        public const string SalesOrder = "sales_order";
        public const string SalesInvoice = "sales_invoice";
        public const string CreditBlock = "credit_block";
        // ----- Purchasing / Payables -----
        public const string PurchaseOrder = "purchase_order";
        public const string GoodsReceipt = "goods_receipt";
        public const string PurchaseInvoice = "purchase_invoice";
        // ----- Inventory / Governance -----
        public const string InventoryApproval = "inventory_approval";
        public const string Integrity = "integrity";
        // ----- CRM -----
        public const string CrmReminder = "crm_reminder";
        public const string CrmAssigned = "crm_assigned";
        public const string CrmTicket = "crm_ticket";
        public const string CrmCallRouted = "crm_call_routed";
        // ----- Chat (P3) -----
        public const string ChatMessage = "chat_message";
        public const string ChatMention = "chat_mention";
        public const string ChatAdded = "chat_added";
        public const string ChatRemoved = "chat_removed";
        // ----- Hub P5 -----
        public const string Announcement = "announcement";
        public const string DocComment = "doc_comment";
        // ----- Calendar -----
        public const string CalendarEvent = "calendar_event";
        // ----- Email: a message delivered to a colleague's mailbox inside the system -----
        public const string MailReceived = "mail_received";
        // ----- Manufacturing (Platform Kernel slice 2) — first notifications this module has ever had -----
        public const string WorkOrderReleased = "work_order_released";
        public const string WorkOrderCompleted = "work_order_completed";

        // A BACKGROUND AGENT'S SUGGESTION: work the assistant prepared (a plan to confirm), never work it did.
        public const string AiSuggestion = "ai_suggestion";

        public enum Prio { Normal, High, Critical }

        // Default presentation per type (recognizes the real producer strings too). Unknown → General.
        public static (string category, string icon, string priority) Meta(string? type) => (type ?? "") switch
        {
            "leave_submitted" or "leave_approved" or "leave_rejected" or "leave_advanced" => ("HR", "ki-calendar-tick", nameof(Prio.Normal)),
            "emp_request_submitted" or "emp_request_approved" or "emp_request_rejected" => ("HR", "ki-file-added", nameof(Prio.Normal)),
            "appraisal_submitted" or "appraisal_acknowledged" or "appraisal_due" => ("HR", "ki-medal-star", nameof(Prio.Normal)),
            "hr_expiry" => ("HR", "ki-shield-cross", nameof(Prio.High)),
            "sales_order" or "sales_invoice" or "delivery_posted" => ("Sales", "ki-handcart", nameof(Prio.Normal)),
            "credit_block" => ("Sales", "ki-lock", nameof(Prio.High)),
            "purchase_order" => ("Purchasing", "ki-purchase", nameof(Prio.Normal)),
            "goods_receipt" => ("Purchasing", "ki-parcel-tracking", nameof(Prio.Normal)),
            "purchase_invoice" => ("Purchasing", "ki-bill", nameof(Prio.Normal)),
            "inventory_approval" or "InventoryApproval" => ("Inventory", "ki-check-square", nameof(Prio.High)),
            "integrity" or "Integrity" => ("Governance", "ki-shield-tick", nameof(Prio.Critical)),
            "opportunity_won" or "crm_reminder" or "crm-reminder" or "crm_automation" or "crm_assigned" or "crm_ticket" => ("CRM", "ki-notification-status", nameof(Prio.Normal)),
            // A call handed to a department is someone waiting on the other end of a phone,
            // which is why it carries a phone icon and High rather than the CRM default.
            "crm_call_routed" => ("CRM", "ki-phone", nameof(Prio.High)),
            "chat_message" or "chat_mention" => ("Chat", "ki-message-text-2", nameof(Prio.Normal)),
            "chat_added" or "chat_removed" => ("Chat", "ki-people", nameof(Prio.Normal)),
            "announcement" => ("Announcement", "ki-notification-bing", nameof(Prio.High)),
            "doc_comment" => ("Comments", "ki-message-text", nameof(Prio.Normal)),
            "calendar_event" => ("Calendar", "ki-calendar-tick", nameof(Prio.Normal)),
            "mail_received" => ("Mail", "ki-sms", nameof(Prio.Normal)),
            "work_order_released" => ("Manufacturing", "ki-rocket", nameof(Prio.Normal)),
            "work_order_completed" => ("Manufacturing", "ki-check-circle", nameof(Prio.Normal)),
            "ai_suggestion" => ("Assistant", "ki-abstract-26", nameof(Prio.Normal)),
            _ => ("General", "ki-notification-status", nameof(Prio.Normal)),
        };

        // A CATEGORY KEY IS STORAGE, NOT DISPLAY. The bell printed the key itself, so an Arabic
        // dashboard showed "Governance" and "Hospital". The key is also what NotificationCategories
        // colours off, so this returns a SEPARATE label: translating the key in place would make
        // every badge fall through to the default colour.
        // Three languages on purpose - the payload beside this already carries bodyEn and bodyFr.
        private static readonly System.Collections.Generic.Dictionary<string, (string Ar, string En, string Fr)> CategoryNames
            = new(System.StringComparer.OrdinalIgnoreCase)
        {
            ["Tasks"] = ("المهام", "Tasks", "Tâches"),
            ["Calendar"] = ("التقويم", "Calendar", "Calendrier"),
            ["Mail"] = ("البريد", "Mail", "Courrier"),
            ["HR"] = ("الموارد البشرية", "HR", "RH"),
            ["CRM"] = ("إدارة العلاقات", "CRM", "CRM"),
            ["Sales"] = ("المبيعات", "Sales", "Ventes"),
            ["Accounting"] = ("المحاسبة", "Accounting", "Comptabilité"),
            ["Inventory"] = ("المخزون", "Inventory", "Stock"),
            ["Purchasing"] = ("المشتريات", "Purchasing", "Achats"),
            ["Announcement"] = ("الإعلانات", "Announcement", "Annonces"),
            ["Governance"] = ("الحوكمة", "Governance", "Gouvernance"),
            ["Chat"] = ("المحادثات", "Chat", "Messagerie"),
            ["Comments"] = ("التعليقات", "Comments", "Commentaires"),
            ["Manufacturing"] = ("التصنيع", "Manufacturing", "Fabrication"),
            ["Hospital"] = ("المستشفى", "Hospital", "Hôpital"),
            // FIVE MODULES THE PRODUCT HAS AND THIS MAP DID NOT. Every other MainMenu module was
            // named here; these were simply never added, so an Arabic screen asking this map for
            // them got the English key back by the fallback below — the rule the fallback exists
            // for is "a category nobody has named yet must look wrong", and these have names.
            ["Platform"] = ("المنصّة", "Platform", "Plateforme"),
            ["Restaurant"] = ("المطعم", "Restaurant", "Restaurant"),
            ["Hyper"] = ("الهايبر", "Hypermarket", "Hypermarché"),
            ["Projects"] = ("المشاريع", "Projects", "Projets"),
            ["Admin"] = ("الإدارة", "Administration", "Administration"),
            ["General"] = ("عام", "General", "Général"),
            // the background agents (BL/Platform/Ai/AssistantAgents.cs): suggestions, mutable like Chat and CRM
            ["Assistant"] = ("المساعد", "Assistant", "Assistant"),
        };

        /// <summary>The module's name in BOTH languages at once, for a bilingual pair.</summary>
        /// <remarks>
        /// ADDITIVE. `CategoryLabel` answers in the CURRENT culture, which is right for a bell that
        /// renders once in one language and wrong for anything that must carry both halves — the
        /// project never collapses a bilingual pair, and an `AskText` holds ar and en together so a
        /// panel opened in Arabic and a report printed in English read from the same value.
        ///
        /// Same fallback as `CategoryLabel`, for the same reason: an unnamed module returns its own
        /// key on both sides so it looks wrong on the screen rather than vanishing from it.
        /// </remarks>
        public static (string Ar, string En) CategoryNamePair(string? category)
        {
            var key = (category ?? "").Trim();
            if (key.Length == 0) { return ("", ""); }
            if (!CategoryNames.TryGetValue(key, out var n)) { return (key, key); }
            return (n.Ar, n.En);
        }

        // An unrecognised key returns ITSELF rather than "" - a category nobody has named yet must
        // look wrong on the screen, not vanish from it.
        public static string CategoryLabel(string? category)
        {
            var key = (category ?? "").Trim();
            if (key.Length == 0) { return ""; }
            if (!CategoryNames.TryGetValue(key, out var n)) { return key; }
            return System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName switch
            {
                "ar" => n.Ar,
                "fr" => n.Fr,
                _ => n.En,
            };
        }

        // Central click-through target. refId meaning is per-type (doc id / customer id / conversation id …).
        // Returns null when there is no sensible destination (caller-supplied url wins over this anyway).
        public static string? UrlFor(string? type, int? refId) => (type ?? "") switch
        {
            "leave_submitted" or "leave_approved" or "leave_rejected" or "leave_advanced" => "/People/Leaves",
            "emp_request_submitted" or "emp_request_approved" or "emp_request_rejected" => "/People/Requests",
            "appraisal_submitted" or "appraisal_acknowledged" or "appraisal_due" => "/Admin/Appraisals",
            "hr_expiry" => "/Admin/DocExpiryAlerts",
            "sales_order" => "/Inventory/SalesOrders",
            "delivery_posted" => "/Inventory/Deliveries",
            "goods_receipt" => "/Inventory/GoodsReceipts",
            "purchase_order" => "/Inventory/PurchaseOrders",
            "purchase_invoice" => "/Accounting/PurchaseInvoices",
            "sales_invoice" => "/Accounting/SalesInvoices",
            "credit_block" => "/Accounting/Customers",
            "opportunity_won" => "/Crm/Opportunities",
            "crm_reminder" or "crm-reminder" or "crm_automation" => "/Crm/Index",
            // THE RECORD, NOT THE LIST. The id is right there in refId, and landing someone on a
            // list to hunt for the thing they were just told about is the notification failing at
            // the last step - the one the reader actually experiences.
            "crm_ticket" => refId.HasValue ? $"/Crm/TicketEditor/{refId.Value}" : "/Crm/Tickets",
            "crm_call_routed" => "/Crm/Calls",
            "integrity" or "Integrity" => "/Inventory/IntegrityReconciliation",
            "inventory_approval" or "InventoryApproval" => "/Inventory/Approvals",
            "chat_message" or "chat_mention" or "chat_added" => refId.HasValue ? $"/Chat?c={refId.Value}" : "/Chat",
            "chat_removed" => "/Chat",
            "announcement" => "/Announcements",
            "calendar_event" => "/Calendar/Index",
            "mail_received" => refId.HasValue ? $"/Comm/View/{refId.Value}" : "/Comm",
            // Slice 2: NotificationProjection always supplies a per-record deep link through
            // IEntityRegistry.BuildUrl, so these are only the fallback for a caller that supplies none.
            "work_order_released" or "work_order_completed" => refId.HasValue ? $"/Inventory/WorkOrderDetails?id={refId.Value}" : "/Inventory/WorkOrders",
            _ => null,
        };
    }
}
