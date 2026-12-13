-- ==========================================================================================
-- Dental phase 3c - discounts on a treatment plan, with an approval limit.
--
--   HospitalBillingSettings.DentalDiscountLimitPct  a discount up to this percent applies at once; above it (or
--                                                   with no limit set) it waits for a manager's approval
--   HospitalDentalPlans.DiscountPct                 the discount in force on the plan (NULL = none)
--   HospitalDentalPlanLines.ListFee                 the line's fee before the discount (NULL = not discounted);
--                                                   Fee stays what is billed, so billing, quotes, cover and the
--                                                   dentist's share read the discounted fee unchanged
--   HospitalDentalDiscounts                         every request: who asked, why, who decided, when
--   FK_HospitalPatientDeposits_DentalPlan           the plan a deposit was taken for must exist (3b column)
--
-- Only work not yet billed is discounted. Removing the discount puts each such line back at its ListFee.
-- Additive, idempotent; every new column NULLable (no existing row is written). Each table is guarded on its own.
-- Read sys.columns afterwards: a clean exit alone does not prove every column landed.
-- ==========================================================================================
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF OBJECT_ID('dbo.HospitalBillingSettings','U') IS NOT NULL AND COL_LENGTH('dbo.HospitalBillingSettings','DentalDiscountLimitPct') IS NULL
    ALTER TABLE dbo.HospitalBillingSettings ADD DentalDiscountLimitPct decimal(5,2) NULL;

IF OBJECT_ID('dbo.HospitalDentalPlans','U') IS NOT NULL AND COL_LENGTH('dbo.HospitalDentalPlans','DiscountPct') IS NULL
    ALTER TABLE dbo.HospitalDentalPlans ADD DiscountPct decimal(5,2) NULL;

IF OBJECT_ID('dbo.HospitalDentalPlanLines','U') IS NOT NULL AND COL_LENGTH('dbo.HospitalDentalPlanLines','ListFee') IS NULL
    ALTER TABLE dbo.HospitalDentalPlanLines ADD ListFee decimal(18,3) NULL;

IF OBJECT_ID('dbo.HospitalDentalPlans','U') IS NOT NULL AND OBJECT_ID('dbo.HospitalDentalDiscounts','U') IS NULL
BEGIN
    CREATE TABLE dbo.HospitalDentalDiscounts (
        ID                    int IDENTITY(1,1) NOT NULL CONSTRAINT PK_HospitalDentalDiscounts PRIMARY KEY,
        CompanyId             int            NOT NULL,
        PlanId                int            NOT NULL CONSTRAINT FK_HospitalDentalDiscounts_Plan REFERENCES dbo.HospitalDentalPlans(ID),
        Pct                   decimal(5,2)   NOT NULL,
        Reason                nvarchar(300)  NOT NULL,
        Status                nvarchar(20)   NOT NULL,
        RequestedByEmployeeId int            NOT NULL,
        RequestedAt           datetime2      NOT NULL,
        DecidedByEmployeeId   int            NULL,
        DecidedAt             datetime2      NULL,
        DecisionNote          nvarchar(300)  NULL,
        CONSTRAINT CK_HospitalDentalDiscounts_Status CHECK (Status IN (N'Pending', N'Applied', N'Rejected', N'Withdrawn')),
        CONSTRAINT CK_HospitalDentalDiscounts_Pct CHECK (Pct > 0 AND Pct <= 100)
    );
    CREATE INDEX IX_HospitalDentalDiscounts_Plan ON dbo.HospitalDentalDiscounts (CompanyId, PlanId);
    CREATE INDEX IX_HospitalDentalDiscounts_Status ON dbo.HospitalDentalDiscounts (CompanyId, Status);
END

-- HospitalPatientDeposits.DentalPlanId (dental phase 3b) gets its foreign key. It has two writers (HospitalDepositService,
-- HospitalDispenseReturnService); today only the first sets the column, after checking plan + company + patient. The key
-- makes the database refuse a bad plan id whoever writes it next. Added only when no row points at a missing plan.
IF OBJECT_ID('dbo.HospitalPatientDeposits','U') IS NOT NULL AND OBJECT_ID('dbo.HospitalDentalPlans','U') IS NOT NULL
   AND COL_LENGTH('dbo.HospitalPatientDeposits','DentalPlanId') IS NOT NULL
   AND OBJECT_ID('dbo.FK_HospitalPatientDeposits_DentalPlan','F') IS NULL
    EXEC('IF NOT EXISTS (SELECT 1 FROM dbo.HospitalPatientDeposits d WHERE d.DentalPlanId IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.HospitalDentalPlans p WHERE p.ID = d.DentalPlanId))
              ALTER TABLE dbo.HospitalPatientDeposits ADD CONSTRAINT FK_HospitalPatientDeposits_DentalPlan FOREIGN KEY (DentalPlanId) REFERENCES dbo.HospitalDentalPlans(ID)');

COMMIT TRANSACTION;
