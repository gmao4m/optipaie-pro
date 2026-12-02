-- ============================================================================
--  OptiPaie PRO - Migration 0049 : the notice period on the contract (1.50.0)
-- ----------------------------------------------------------------------------
--  Purely ADDITIVE: one NEW nullable column. No existing row is updated, no
--  value is computed, no default is written - NULL means "not filled", and the
--  end-of-service paper prints the line only when it is filled. The
--  bootstrapper takes a pre-migration backup first.
--
--  NoticeDays  « Préavis (jours) » / « مهلة الإشعار (أيام) ». On a terminated
--              contract it holds the notice of that exit (as confirmed in the
--              termination dialog).
-- ============================================================================

ALTER TABLE EmploymentContracts ADD COLUMN NoticeDays INTEGER NULL CHECK (NoticeDays IS NULL OR NoticeDays >= 0);
