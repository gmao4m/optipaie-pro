-- ============================================================================
--  OptiPaie PRO - Migration 0051 : the expiry date of a training (1.53.0)
-- ----------------------------------------------------------------------------
--  Purely ADDITIVE: one NEW nullable column. No existing row is updated, no
--  value is computed, no default is written - NULL means "no expiry" (most
--  trainings have none). Only a date the user typed is ever stored: the program
--  invents no legal validity period. The bootstrapper takes a pre-migration
--  backup first.
--
--  ExpiryDate  « Expire le » / « تاريخ الانتهاء » of THIS employee's training or
--              authorisation (habilitation, permis, CACES...).
-- ============================================================================

ALTER TABLE TrainingParticipants ADD COLUMN ExpiryDate TEXT NULL;
