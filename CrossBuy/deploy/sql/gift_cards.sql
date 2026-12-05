-- GIFT CARDS / STORED VALUE. Additive, idempotent. NOT a migration.
--   GiftCards          — the card header (face value, status, expiry). The live balance is DERIVED, not stored here.
--   GiftCardMovements  — the signed money ledger per card; balance = SUM(Amount). Reverse-never-delete.
-- GL: issuing a card is Dr cash / Cr gift-card LIABILITY (posted by GiftCardService through JournalEntryService, the
-- sole GL writer). Redemption draws the liability down via the sale-settlement tender, like the loyalty «Points» tender.
SET NOCOUNT ON;

IF OBJECT_ID('GiftCards','U') IS NULL
BEGIN
    CREATE TABLE GiftCards (
        ID                   INT IDENTITY(1,1) PRIMARY KEY,
        CompanyID            INT           NOT NULL,
        Code                 NVARCHAR(40)  NOT NULL,          -- what the bearer presents (unique per company)
        CustomerId           INT           NULL,              -- optional: registered to a known guest
        CurrencyId           INT           NULL,              -- null = company functional currency
        InitialAmount        DECIMAL(18,3) NOT NULL,          -- face value sold (display; live balance is derived)
        Status               NVARCHAR(20)  NOT NULL,          -- Active | Void
        ExpiryDate           DATETIME2     NULL,
        IssuedByEmployeeId    INT          NULL,
        IssueJournalEntryId   INT          NULL,              -- the Dr cash / Cr liability entry (reversal on void)
        CreatedAt            DATETIME2     NOT NULL,
        CreatedBy            INT           NULL
    );
    -- a code identifies ONE card within a company
    CREATE UNIQUE INDEX UX_GiftCards_Code ON GiftCards (CompanyID, Code);
    CREATE INDEX IX_GiftCards_Customer ON GiftCards (CompanyID, CustomerId);
END;

IF OBJECT_ID('GiftCardMovements','U') IS NULL
BEGIN
    CREATE TABLE GiftCardMovements (
        ID              INT IDENTITY(1,1) PRIMARY KEY,
        CompanyID       INT           NOT NULL,
        GiftCardId      INT           NOT NULL,
        Kind            NVARCHAR(30)  NOT NULL,          -- Issue | TopUp | Redeem | RedeemReversal | Void
        Amount          DECIMAL(18,3) NOT NULL,          -- signed money: +issue/+topup, -redeem/-void
        SourceInvoiceId INT           NULL,              -- the sale a Redeem paid toward (trace + reversal anchor)
        SourceDocType   NVARCHAR(40)  NULL,
        SourceDocId     INT           NULL,
        CreatedAt       DATETIME2     NOT NULL,
        CreatedBy       INT           NULL
    );
    CREATE INDEX IX_GiftCardMovements_Card    ON GiftCardMovements (CompanyID, GiftCardId);
    CREATE INDEX IX_GiftCardMovements_Invoice ON GiftCardMovements (SourceInvoiceId);
END;

SELECT OBJECT_ID('GiftCards','U') AS GiftCardsTable,
       OBJECT_ID('GiftCardMovements','U') AS GiftCardMovementsTable;
