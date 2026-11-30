-- ============================================================================
--  OptiPaie PRO - Migration 0046 : standing primes, real days, paid hours
-- ----------------------------------------------------------------------------
--  Purely ADDITIVE. Every new column is NULLABLE and NULL means "behave exactly
--  as before this version". No existing row is updated, emptied or deleted, and no
--  saved payslip is touched. The bootstrapper takes a pre-migration backup first.
--
--  1. EmployeeElements — a prime that comes back every month:
--       Mode         NULL = a row written before 0046 (paid exactly as before:
--                    a fixed amount, never prorated); 1 = fixed amount (DA);
--                    2 = percentage of the base salary (stored in Rate, e.g. 15).
--       StartMonth / EndMonth  first day of the first / last month it applies
--                    (NULL = no limit).
--  2. PayrollElements.ProrateWithDays — NULL = the default rule (shown on screen):
--       a monthly gain follows the days actually worked; 1 = always; 0 = never.
--  3. CompanyWorkCalendar — the overtime / special-day rates, ONE place:
--       NULL = the shipped default (overtime +50 %, night overtime +75 %,
--       rest day +100 %, public holiday +100 %, 173.33 h a month).
--  4. AttendanceRecords.NightHours — part of the day's overtime worked at night.
--  5. Payslips.WorkableDays — the month's days the payslip was prorated against,
--       so it can print "24 / 31". NULL on every payslip saved before 0046 (they
--       print exactly as before).
-- ============================================================================

ALTER TABLE EmployeeElements ADD COLUMN Mode INTEGER NULL;
ALTER TABLE EmployeeElements ADD COLUMN StartMonth TEXT NULL;
ALTER TABLE EmployeeElements ADD COLUMN EndMonth TEXT NULL;
ALTER TABLE EmployeeElements ADD COLUMN UpdatedAtUtc TEXT NULL;

ALTER TABLE PayrollElements ADD COLUMN ProrateWithDays INTEGER NULL;

ALTER TABLE CompanyWorkCalendar ADD COLUMN OvertimePercent TEXT NULL;
ALTER TABLE CompanyWorkCalendar ADD COLUMN NightOvertimePercent TEXT NULL;
ALTER TABLE CompanyWorkCalendar ADD COLUMN RestDayPercent TEXT NULL;
ALTER TABLE CompanyWorkCalendar ADD COLUMN HolidayPercent TEXT NULL;
ALTER TABLE CompanyWorkCalendar ADD COLUMN MonthlyHours TEXT NULL;

ALTER TABLE AttendanceRecords ADD COLUMN NightHours TEXT NULL;

ALTER TABLE Payslips ADD COLUMN WorkableDays TEXT NULL;
