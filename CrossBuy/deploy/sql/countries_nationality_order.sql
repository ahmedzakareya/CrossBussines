-- ==========================================================================================
-- Reference data SQL-188 - sg106: every country's nationality in the column its name says.
--
-- CountriesLookup.NationalityName is the Arabic nationality and NationalityNameEn the English one (the house Name/NameEn
-- convention, and what the column names say). The table held them the other way round on every row but Kuwait, so each
-- reader had to compensate: the employee profile read them crossed (and so showed Kuwait in the wrong language), the
-- patient screen guessed by script. This slice puts every row in the documented order, and the two readers now read
-- the columns straight (same landing). Gaps file section 29.
--
--   1. both nationality values trimmed (Kuwait's Arabic carried a trailing space);
--   2. the two values swapped, ONLY on a row whose NationalityName has no Arabic letter and whose NationalityNameEn has
--      one (matched by content, never by ID: a row already in order, or replayed, is left alone);
--   3. Kuwait's English nationality "Kuwaity" spelled "Kuwaiti" (matched by the country name and the old value);
--   4. two trusted checks keep the order for every later write:
--        CK_CountriesLookup_NationalityAr  NationalityName has an Arabic letter (or is empty)
--        CK_CountriesLookup_NationalityEn  NationalityNameEn has no Arabic character
--
-- Blast radius: the two nationality columns of CountriesLookup only (country names, flags and IDs are untouched), and
-- two check constraints on it. No key, no trigger, no other table.
-- A row this script cannot place (both values Arabic, or neither) is refused and named: which word is the nationality
-- is a person's decision, never this script's. Idempotent.
-- The Arabic letter range is U+0621..U+064A and the Arabic block U+0600..U+06FF, compared by code point (BIN2), so the
-- file stays ASCII and the test does not depend on the column collation.
-- Guard error 53711; read-back error 53712.
-- ==========================================================================================
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET ANSI_PADDING ON;
SET ANSI_WARNINGS ON;
SET ARITHABORT ON;
SET CONCAT_NULL_YIELDS_NULL ON;
SET NUMERIC_ROUNDABORT OFF;
SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF COL_LENGTH('dbo.CountriesLookup','NationalityName') IS NULL OR COL_LENGTH('dbo.CountriesLookup','NationalityNameEn') IS NULL
    THROW 53711, 'countries_nationality_order.sql: dbo.CountriesLookup with NationalityName and NationalityNameEn was not found.', 1;

DECLARE @letter nvarchar(20) = N'%[' + NCHAR(1569) + N'-' + NCHAR(1610) + N']%';   -- an Arabic letter
DECLARE @block  nvarchar(20) = N'%[' + NCHAR(1536) + N'-' + NCHAR(1791) + N']%';   -- any Arabic character

-- 1. trim (only where there is something to trim)
UPDATE dbo.CountriesLookup SET NationalityName = LTRIM(RTRIM(NationalityName))
 WHERE DATALENGTH(NationalityName) <> DATALENGTH(LTRIM(RTRIM(NationalityName)));
UPDATE dbo.CountriesLookup SET NationalityNameEn = LTRIM(RTRIM(NationalityNameEn))
 WHERE DATALENGTH(NationalityNameEn) <> DATALENGTH(LTRIM(RTRIM(NationalityNameEn)));

-- 2. swap the crossed rows, by content
UPDATE dbo.CountriesLookup SET NationalityName = NationalityNameEn, NationalityNameEn = NationalityName
 WHERE NationalityName   COLLATE Latin1_General_BIN2 NOT LIKE @block
   AND NationalityNameEn COLLATE Latin1_General_BIN2 LIKE @letter;

-- 3. Kuwait's English nationality
UPDATE dbo.CountriesLookup SET NationalityNameEn = N'Kuwaiti'
 WHERE CountryName = N'Kuwait' AND NationalityNameEn = N'Kuwaity';

-- a row still out of order: refuse, and say which
DECLARE @bad nvarchar(3000) = (
    SELECT STRING_AGG(CONCAT(CountryName, ' (id ', ID, ')'), '; ')
    FROM dbo.CountriesLookup
    WHERE NOT (NationalityName = N'' OR NationalityName COLLATE Latin1_General_BIN2 LIKE @letter)
       OR NationalityNameEn COLLATE Latin1_General_BIN2 LIKE @block);
IF @bad IS NOT NULL
BEGIN
    DECLARE @msg nvarchar(3500) = CONCAT('These countries cannot be put in order by this script (both nationality values are Arabic, or neither is): ',
        @bad, '. Correct them by hand (NationalityName Arabic, NationalityNameEn English), then run this slice again.');
    THROW 53711, @msg, 1;
END;

-- 4. the order holds for every later write (the letters are written into the constraint text, not looked up)
DECLARE @ddl nvarchar(max);
IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_CountriesLookup_NationalityAr' AND parent_object_id = OBJECT_ID('dbo.CountriesLookup'))
BEGIN
    SET @ddl = N'ALTER TABLE dbo.CountriesLookup WITH CHECK ADD CONSTRAINT CK_CountriesLookup_NationalityAr CHECK '
             + N'(NationalityName = N'''' OR NationalityName COLLATE Latin1_General_BIN2 LIKE N''' + @letter + N''')';
    EXEC sp_executesql @ddl;
END;
IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_CountriesLookup_NationalityEn' AND parent_object_id = OBJECT_ID('dbo.CountriesLookup'))
BEGIN
    SET @ddl = N'ALTER TABLE dbo.CountriesLookup WITH CHECK ADD CONSTRAINT CK_CountriesLookup_NationalityEn CHECK '
             + N'(NationalityNameEn COLLATE Latin1_General_BIN2 NOT LIKE N''' + @block + N''')';
    EXEC sp_executesql @ddl;
END;

-- read back: what was written is what is there
IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_CountriesLookup_NationalityAr' AND parent_object_id = OBJECT_ID('dbo.CountriesLookup')
                  AND is_not_trusted = 0 AND is_disabled = 0)
   OR NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_CountriesLookup_NationalityEn' AND parent_object_id = OBJECT_ID('dbo.CountriesLookup')
                  AND is_not_trusted = 0 AND is_disabled = 0)
   OR EXISTS (SELECT 1 FROM dbo.CountriesLookup
              WHERE NOT (NationalityName = N'' OR NationalityName COLLATE Latin1_General_BIN2 LIKE @letter)
                 OR NationalityNameEn COLLATE Latin1_General_BIN2 LIKE @block
                 OR NationalityNameEn = N'Kuwaity'
                 OR DATALENGTH(NationalityName) <> DATALENGTH(LTRIM(RTRIM(NationalityName)))
                 OR DATALENGTH(NationalityNameEn) <> DATALENGTH(LTRIM(RTRIM(NationalityNameEn))))
    THROW 53712, 'countries_nationality_order.sql: the nationality order or its two checks did not read back as written.', 1;

COMMIT TRANSACTION;
