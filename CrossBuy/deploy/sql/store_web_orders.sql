-- ==========================================================================================
-- Store SQL-119 - GAPS section 22 PHASE 1: a shopper's order from the online store.
--
-- The anonymous storefront writes ONLY its own intake rows here (like a CRM web-form submission). It never writes a
-- customer, a sales order, stock or a journal: a signed-in employee accepts the web order, and only then does the
-- existing SellingService create the customer's sales order. Rejected orders keep their reason.
--
--   StoreSettings     (new) one row per company: flat shipping fee, free shipping from, sell when out of stock, max qty
--   StoreOrders       (new) the web order: buyer, address, totals as priced by the server, status, the link it led to
--   StoreOrderLines   (new) the lines, with the item's code, name and price frozen as the shopper saw them
--
-- New tables only. Idempotent.
-- ==========================================================================================
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF OBJECT_ID('dbo.Items','U') IS NULL OR OBJECT_ID('dbo.Customers','U') IS NULL OR OBJECT_ID('dbo.SalesOrders','U') IS NULL
    THROW 52650, 'dbo.Items, dbo.Customers and dbo.SalesOrders must exist first.', 1;

IF OBJECT_ID('dbo.StoreSettings','U') IS NULL
BEGIN
    CREATE TABLE dbo.StoreSettings (
        CompanyID int NOT NULL,
        ShippingFee decimal(19,4) NOT NULL CONSTRAINT DF_StoreSettings_ShippingFee DEFAULT (0),
        FreeShippingFrom decimal(19,4) NULL,
        SellOutOfStock bit NOT NULL CONSTRAINT DF_StoreSettings_SellOutOfStock DEFAULT (0),
        MaxQtyPerLine int NOT NULL CONSTRAINT DF_StoreSettings_MaxQtyPerLine DEFAULT (20),
        UpdatedAt datetime2 NULL,
        UpdatedBy nvarchar(450) NULL,
        CONSTRAINT PK_StoreSettings PRIMARY KEY (CompanyID),
        CONSTRAINT CK_StoreSettings_Money CHECK (ShippingFee >= 0 AND (FreeShippingFrom IS NULL OR FreeShippingFrom > 0)),
        CONSTRAINT CK_StoreSettings_MaxQty CHECK (MaxQtyPerLine BETWEEN 1 AND 1000)
    );
END

IF OBJECT_ID('dbo.StoreOrders','U') IS NULL
BEGIN
    CREATE TABLE dbo.StoreOrders (
        ID int IDENTITY(1,1) NOT NULL,
        CompanyID int NOT NULL,
        OrderNo nvarchar(20) NULL,
        PublicKey nvarchar(32) NOT NULL,
        ClientKey nvarchar(64) NOT NULL,
        Status nvarchar(10) NOT NULL,
        CustomerName nvarchar(120) NOT NULL,
        Phone nvarchar(30) NOT NULL,
        Email nvarchar(160) NULL,
        Country nvarchar(2) NOT NULL,
        City nvarchar(80) NOT NULL,
        Area nvarchar(80) NULL,
        AddressLine nvarchar(300) NOT NULL,
        Notes nvarchar(500) NULL,
        CurrencyId int NULL,
        SubTotal decimal(19,4) NOT NULL,
        TaxTotal decimal(19,4) NOT NULL,
        ShippingFee decimal(19,4) NOT NULL,
        GrandTotal decimal(19,4) NOT NULL,
        CreatedAt datetime2 NOT NULL,
        CustomerId int NULL,
        SalesOrderId int NULL,
        DecidedAt datetime2 NULL,
        DecidedBy nvarchar(450) NULL,
        RejectReason nvarchar(300) NULL,
        CONSTRAINT PK_StoreOrders PRIMARY KEY (ID),
        CONSTRAINT FK_StoreOrders_Customer FOREIGN KEY (CustomerId) REFERENCES dbo.Customers (ID),
        CONSTRAINT FK_StoreOrders_SalesOrder FOREIGN KEY (SalesOrderId) REFERENCES dbo.SalesOrders (ID),
        CONSTRAINT CK_StoreOrders_Status CHECK (Status IN ('New', 'Accepted', 'Rejected')),
        CONSTRAINT CK_StoreOrders_Country CHECK (Country IN ('KW', 'SA', 'AE', 'BH', 'QA', 'OM', 'EG')),
        CONSTRAINT CK_StoreOrders_Money CHECK (SubTotal >= 0 AND TaxTotal >= 0 AND ShippingFee >= 0 AND GrandTotal = SubTotal + TaxTotal + ShippingFee),
        CONSTRAINT CK_StoreOrders_Accepted CHECK (Status <> 'Accepted' OR (SalesOrderId IS NOT NULL AND CustomerId IS NOT NULL AND DecidedAt IS NOT NULL)),
        CONSTRAINT CK_StoreOrders_Rejected CHECK (Status <> 'Rejected' OR (RejectReason IS NOT NULL AND DecidedAt IS NOT NULL))
    );
    CREATE UNIQUE INDEX UX_StoreOrders_PublicKey ON dbo.StoreOrders (PublicKey);
    CREATE UNIQUE INDEX UX_StoreOrders_Company_ClientKey ON dbo.StoreOrders (CompanyID, ClientKey);
    CREATE UNIQUE INDEX UX_StoreOrders_Company_OrderNo ON dbo.StoreOrders (CompanyID, OrderNo) WHERE OrderNo IS NOT NULL;
    CREATE INDEX IX_StoreOrders_Company_Status ON dbo.StoreOrders (CompanyID, Status, CreatedAt);
END

IF OBJECT_ID('dbo.StoreOrderLines','U') IS NULL
BEGIN
    CREATE TABLE dbo.StoreOrderLines (
        ID int IDENTITY(1,1) NOT NULL,
        StoreOrderId int NOT NULL,
        [LineNo] int NOT NULL,
        ItemId int NOT NULL,
        ItemCode nvarchar(100) NOT NULL,
        ItemName nvarchar(300) NOT NULL,
        Qty decimal(19,4) NOT NULL,
        UnitPrice decimal(19,4) NOT NULL,
        TaxRate decimal(9,4) NOT NULL,
        LineTotal decimal(19,4) NOT NULL,
        CONSTRAINT PK_StoreOrderLines PRIMARY KEY (ID),
        CONSTRAINT FK_StoreOrderLines_Order FOREIGN KEY (StoreOrderId) REFERENCES dbo.StoreOrders (ID),
        CONSTRAINT FK_StoreOrderLines_Item FOREIGN KEY (ItemId) REFERENCES dbo.Items (ID),
        CONSTRAINT CK_StoreOrderLines_Values CHECK (Qty > 0 AND UnitPrice > 0 AND TaxRate >= 0 AND TaxRate <= 100 AND LineTotal >= 0)
    );
    CREATE UNIQUE INDEX UX_StoreOrderLines_Order_LineNo ON dbo.StoreOrderLines (StoreOrderId, [LineNo]);
END

-- read back: three tables, their trusted keys and checks
IF (SELECT COUNT(*) FROM sys.columns WHERE object_id = OBJECT_ID('dbo.StoreSettings')) <> 7
   OR (SELECT COUNT(*) FROM sys.columns WHERE object_id = OBJECT_ID('dbo.StoreOrders')) <> 25
   OR (SELECT COUNT(*) FROM sys.columns WHERE object_id = OBJECT_ID('dbo.StoreOrderLines')) <> 10
   OR (SELECT COUNT(*) FROM sys.foreign_keys WHERE parent_object_id IN (OBJECT_ID('dbo.StoreOrders'), OBJECT_ID('dbo.StoreOrderLines')) AND is_not_trusted = 0) <> 4
   OR (SELECT COUNT(*) FROM sys.check_constraints WHERE parent_object_id IN (OBJECT_ID('dbo.StoreSettings'), OBJECT_ID('dbo.StoreOrders'), OBJECT_ID('dbo.StoreOrderLines')) AND is_not_trusted = 0) <> 8
    THROW 52651, 'store_web_orders.sql did not read back as written.', 1;

COMMIT TRANSACTION;
