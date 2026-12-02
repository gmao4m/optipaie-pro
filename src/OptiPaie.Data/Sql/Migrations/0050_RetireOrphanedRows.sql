-- ============================================================================
--  OptiPaie PRO - Migration 0050 : retire the records left behind by a deleted
--  employee (1.50.0)
-- ----------------------------------------------------------------------------
--  Up to 1.32.x a deletion could remove an employee (and his company) while his
--  loans, leave, attendance, equipment and documents stayed live - the trial's
--  demo reset of 22 July 2026 did exactly that. No screen shows them (every list
--  joins live employees), but the tables still count them.
--
--  This step RETIRES them (IsDeleted = 1, never a physical delete), so the
--  tables say what the screens say. It NEVER touches payslips, payroll runs or
--  the loan movements (payroll and CNAS history stay exactly as they are).
--  Equipment still held by a deleted employee is marked returned and the asset
--  becomes available again. Each retired loan and returned asset leaves a line
--  in the audit log. The bootstrapper takes a pre-migration backup first.
--  From 1.50.0 an employee with any history can no longer be deleted.
-- ============================================================================

-- loans: one audit line each (money), then retired
INSERT INTO AuditLog (EntityType, EntityId, Action, Summary, OldValue, NewValue, Actor, CreatedAtUtc, CompanyId)
SELECT 'Loan', l.Id, 6, 'Retiré à la mise à jour : appartenait à un employé supprimé (' || e.LastNameFr || ')', l.Principal, NULL,
       'OptiPaie (mise à jour 0050)', strftime('%Y-%m-%d %H:%M:%SZ', 'now'), e.CompanyId
FROM Loans l JOIN Employees e ON e.Id = l.EmployeeId
WHERE e.IsDeleted = 1 AND l.IsDeleted = 0;

UPDATE Loans SET IsDeleted = 1, UpdatedAtUtc = strftime('%Y-%m-%d %H:%M:%SZ', 'now')
WHERE IsDeleted = 0 AND EmployeeId IN (SELECT Id FROM Employees WHERE IsDeleted = 1);

-- equipment still held by a deleted employee: the asset becomes available again (unless someone
-- else still holds it), the assignment is closed with today's date
INSERT INTO AuditLog (EntityType, EntityId, Action, Summary, OldValue, NewValue, Actor, CreatedAtUtc, CompanyId)
SELECT 'Asset', a.AssetId, 8, 'Rendu à la mise à jour : était attribué à un employé supprimé (' || e.LastNameFr || ')', NULL, NULL,
       'OptiPaie (mise à jour 0050)', strftime('%Y-%m-%d %H:%M:%SZ', 'now'), e.CompanyId
FROM AssetAssignments a JOIN Employees e ON e.Id = a.EmployeeId
WHERE e.IsDeleted = 1 AND a.IsDeleted = 0 AND a.ReturnedDate IS NULL;

UPDATE Assets SET Status = 1, UpdatedAtUtc = strftime('%Y-%m-%d %H:%M:%SZ', 'now')
WHERE Status = 2 AND IsDeleted = 0
  AND Id IN (SELECT a.AssetId FROM AssetAssignments a JOIN Employees e ON e.Id = a.EmployeeId
             WHERE e.IsDeleted = 1 AND a.IsDeleted = 0 AND a.ReturnedDate IS NULL)
  AND NOT EXISTS (SELECT 1 FROM AssetAssignments b JOIN Employees f ON f.Id = b.EmployeeId
                  WHERE b.AssetId = Assets.Id AND f.IsDeleted = 0 AND b.IsDeleted = 0 AND b.ReturnedDate IS NULL);

UPDATE AssetAssignments SET ReturnedDate = strftime('%Y-%m-%d 00:00:00Z', 'now'),
       Notes = COALESCE(Notes || ' · ', '') || 'Rendu à la mise à jour (employé supprimé)'
WHERE IsDeleted = 0 AND ReturnedDate IS NULL AND EmployeeId IN (SELECT Id FROM Employees WHERE IsDeleted = 1);

-- the rest of a deleted employee's records: retired
UPDATE LeaveRequests        SET IsDeleted = 1 WHERE IsDeleted = 0 AND EmployeeId IN (SELECT Id FROM Employees WHERE IsDeleted = 1);
UPDATE LeaveOpeningBalances SET IsDeleted = 1 WHERE IsDeleted = 0 AND EmployeeId IN (SELECT Id FROM Employees WHERE IsDeleted = 1);
UPDATE AttendanceRecords    SET IsDeleted = 1 WHERE IsDeleted = 0 AND EmployeeId IN (SELECT Id FROM Employees WHERE IsDeleted = 1);
UPDATE EmploymentContracts  SET IsDeleted = 1 WHERE IsDeleted = 0 AND EmployeeId IN (SELECT Id FROM Employees WHERE IsDeleted = 1);
UPDATE WorkCertificates     SET IsDeleted = 1 WHERE IsDeleted = 0 AND EmployeeId IN (SELECT Id FROM Employees WHERE IsDeleted = 1);
UPDATE Evaluations          SET IsDeleted = 1 WHERE IsDeleted = 0 AND EmployeeId IN (SELECT Id FROM Employees WHERE IsDeleted = 1);
UPDATE BehaviorLogs         SET IsDeleted = 1 WHERE IsDeleted = 0 AND EmployeeId IN (SELECT Id FROM Employees WHERE IsDeleted = 1);
UPDATE TrainingParticipants SET IsDeleted = 1 WHERE IsDeleted = 0 AND EmployeeId IN (SELECT Id FROM Employees WHERE IsDeleted = 1);
UPDATE AssetAssignments     SET IsDeleted = 1 WHERE IsDeleted = 0 AND EmployeeId IN (SELECT Id FROM Employees WHERE IsDeleted = 1);
UPDATE EmployeeElements     SET IsActive = 0  WHERE IsActive = 1 AND EmployeeId IN (SELECT Id FROM Employees WHERE IsDeleted = 1);
