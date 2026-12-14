-- ==========================================================================================
-- Dental phase 3k - a plan line and a claim line can only name a real tooth.
--
--   CK_HospitalDentalPlanLines_Tooth   Tooth NULL, or an FDI permanent tooth (11-48, unit 1-8) or primary tooth (51-85, unit 1-5)
--   CK_HospitalClaimLines_Tooth        the same rule
--
-- The rule is the one HospitalDentalFindings and HospitalDentalVisits already carry (hospital_h15_dental.sql), so a tooth
-- that can be charted can be planned and claimed, and nothing else can. Tooth on a claim line goes to the payer as the
-- FHIR bodySite (dental phase 3h), so a number outside the FDI chart would be a claim the payer rejects.
--
-- Each CHECK is counted against the existing rows first: a row outside the rule THROWs (51862 plan lines, 51863 claim
-- lines) naming how many and the first ID, before anything is added. A missing table or column THROWs 51861 before the
-- transaction. Everything is read back at the end (CHECK present, on the Tooth column, trusted and enabled): THROW
-- 51864 rolls the whole change back.
-- LOCK_TIMEOUT: a schema lock not granted within 60 s raises 1222 and XACT_ABORT rolls everything back, rather than
-- queueing behind a busy table (and making every reader of it queue behind this script).
-- ==========================================================================================
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET XACT_ABORT ON;
SET LOCK_TIMEOUT 60000;

IF COL_LENGTH('dbo.HospitalDentalPlanLines', 'Tooth') IS NULL OR COL_LENGTH('dbo.HospitalClaimLines', 'Tooth') IS NULL
    THROW 51861, 'HospitalDentalPlanLines.Tooth or HospitalClaimLines.Tooth is missing: apply hospital_h15_dental.sql and hospital_dental_p3h_claim_teeth.sql first, then run this again.', 1;

BEGIN TRANSACTION;

DECLARE @bad int, @first int, @msg nvarchar(400);

IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_HospitalDentalPlanLines_Tooth' AND parent_object_id = OBJECT_ID(N'dbo.HospitalDentalPlanLines'))
BEGIN
    SELECT @bad = COUNT(*), @first = MIN(ID) FROM dbo.HospitalDentalPlanLines
     WHERE Tooth IS NOT NULL
       AND NOT ((Tooth BETWEEN 11 AND 48 AND Tooth % 10 BETWEEN 1 AND 8) OR (Tooth BETWEEN 51 AND 85 AND Tooth % 10 BETWEEN 1 AND 5));
    IF @bad > 0
    BEGIN
        SET @msg = CONCAT(N'', @bad, N' treatment plan line(s) name a tooth outside the FDI chart (first ID ', @first,
            N'). Correct or clear the tooth on those lines, then run this again. Nothing was changed.');
        THROW 51862, @msg, 1;
    END;
    EXEC(N'ALTER TABLE dbo.HospitalDentalPlanLines WITH CHECK ADD CONSTRAINT CK_HospitalDentalPlanLines_Tooth CHECK (Tooth IS NULL OR (Tooth BETWEEN 11 AND 48 AND Tooth % 10 BETWEEN 1 AND 8) OR (Tooth BETWEEN 51 AND 85 AND Tooth % 10 BETWEEN 1 AND 5))');
END;

IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_HospitalClaimLines_Tooth' AND parent_object_id = OBJECT_ID(N'dbo.HospitalClaimLines'))
BEGIN
    SELECT @bad = COUNT(*), @first = MIN(ID) FROM dbo.HospitalClaimLines
     WHERE Tooth IS NOT NULL
       AND NOT ((Tooth BETWEEN 11 AND 48 AND Tooth % 10 BETWEEN 1 AND 8) OR (Tooth BETWEEN 51 AND 85 AND Tooth % 10 BETWEEN 1 AND 5));
    IF @bad > 0
    BEGIN
        SET @msg = CONCAT(N'', @bad, N' insurance claim line(s) name a tooth outside the FDI chart (first ID ', @first,
            N'). Correct or clear the tooth on those lines, then run this again. Nothing was changed.');
        THROW 51863, @msg, 1;
    END;
    EXEC(N'ALTER TABLE dbo.HospitalClaimLines WITH CHECK ADD CONSTRAINT CK_HospitalClaimLines_Tooth CHECK (Tooth IS NULL OR (Tooth BETWEEN 11 AND 48 AND Tooth % 10 BETWEEN 1 AND 8) OR (Tooth BETWEEN 51 AND 85 AND Tooth % 10 BETWEEN 1 AND 5))');
END;

-- read-back: each CHECK exists on its own table, sits on the Tooth column, and is trusted and enabled
IF (SELECT COUNT(*)
      FROM sys.check_constraints k
      JOIN sys.columns c ON c.object_id = k.parent_object_id AND c.column_id = k.parent_column_id
     WHERE c.name = N'Tooth' AND k.is_not_trusted = 0 AND k.is_disabled = 0
       AND ((k.name = N'CK_HospitalDentalPlanLines_Tooth' AND k.parent_object_id = OBJECT_ID(N'dbo.HospitalDentalPlanLines'))
         OR (k.name = N'CK_HospitalClaimLines_Tooth'     AND k.parent_object_id = OBJECT_ID(N'dbo.HospitalClaimLines')))) <> 2
    THROW 51864, 'Dental phase 3k did not land whole (a tooth CHECK is missing, not on the Tooth column, untrusted or disabled); everything was rolled back.', 1;

COMMIT TRANSACTION;
