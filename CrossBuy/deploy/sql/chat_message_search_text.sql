-- ==========================================================================================
-- Communication SQL-184 - chat search that finds Arabic as it is typed (gap P1.1, Primary 2026-12-26). A chat search
-- used to match the message text letter for letter, so «مستشفى» missed «المستشفى», «الأشعة» missed «اشعه» and «فاتورة»
-- missed «فاتوره». Each message now carries its search form, built by the application's one normaliser
-- (BL/Communication/ChatSearchText): diacritics and tatweel dropped, أ/إ/آ→ا, ى→ي, ة→ه, a leading «ال» dropped,
-- Arabic-Indic digits as Western ones, Latin in lower case; the file's name and a voice message's transcript too.
--
--   ChatMessages.SearchText        nvarchar(max) NULL (NULL on a deleted message, and on rows from before this slice
--                                  until the application fills them)
--   IX_ChatMessages_Search         (ConversationId, ID) INCLUDE (SenderEmployeeId, CreatedAt, AttachmentType, SearchText)
--                                  WHERE SearchText IS NOT NULL: a search reads only live, indexed messages
--
-- NO DATA WRITTEN. Existing rows are filled by the application, from the same normaliser, the first time a member of
-- their conversation searches (in batches of 500): a T-SQL copy of the folding rules would be a second normaliser,
-- and the two could drift. Clearing the column (SET SearchText = NULL) re-indexes after a rule change the same way.
-- Idempotent. Needs chat_p3.sql (ChatMessages) first.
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

IF OBJECT_ID('dbo.ChatMessages','U') IS NULL
    THROW 53831, 'Run chat_p3.sql first: dbo.ChatMessages does not exist.', 1;

IF COL_LENGTH('dbo.ChatMessages', 'SearchText') IS NULL
    ALTER TABLE dbo.ChatMessages ADD SearchText nvarchar(max) NULL;

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_ChatMessages_Search' AND object_id = OBJECT_ID('dbo.ChatMessages'))
    EXEC(N'CREATE INDEX IX_ChatMessages_Search ON dbo.ChatMessages (ConversationId, ID) INCLUDE (SenderEmployeeId, CreatedAt, AttachmentType, SearchText) WHERE SearchText IS NOT NULL');

-- read back: the column as written, the index filtered on it and keyed on the conversation
IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID('dbo.ChatMessages') AND name = 'SearchText'
               AND system_type_id = TYPE_ID('nvarchar') AND max_length = -1 AND is_nullable = 1)
   OR NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.ChatMessages') AND name = 'IX_ChatMessages_Search'
               AND has_filter = 1 AND filter_definition LIKE '%SearchText%IS NOT NULL%' AND is_disabled = 0)
   OR NOT EXISTS (SELECT 1 FROM sys.index_columns ic JOIN sys.indexes i ON i.object_id = ic.object_id AND i.index_id = ic.index_id
               WHERE i.object_id = OBJECT_ID('dbo.ChatMessages') AND i.name = 'IX_ChatMessages_Search' AND ic.key_ordinal = 1
               AND COL_NAME(ic.object_id, ic.column_id) = 'ConversationId')
    THROW 53832, 'chat_message_search_text.sql did not read back as written.', 1;

COMMIT TRANSACTION;
