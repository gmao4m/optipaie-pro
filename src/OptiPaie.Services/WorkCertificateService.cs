using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using OptiPaie.Common.Validation;
using OptiPaie.Core.Dtos;
using OptiPaie.Core.Entities;
using OptiPaie.Core.Enums;
using OptiPaie.Core.Interfaces.Repositories;
using OptiPaie.Core.Interfaces.Services;
using OptiPaie.Core.Primitives;

namespace OptiPaie.Services
{
    /// <summary>
    /// Work-certificate orchestration. Stores only the issue metadata and auto-numbers a
    /// new certificate; the document content is assembled LIVE from the shared employee
    /// and company records when it is printed, so a certificate always reflects the
    /// current data. Nothing about the employee or company is duplicated here.
    /// </summary>
    public sealed class WorkCertificateService : IWorkCertificateService
    {
        private readonly IUnitOfWorkFactory _unitOfWorkFactory;

        private readonly OptiPaie.Core.Security.IAccessContext _access;

        public WorkCertificateService(IUnitOfWorkFactory unitOfWorkFactory, OptiPaie.Core.Security.IAccessContext access = null)
        {
            _unitOfWorkFactory = Guard.AgainstNull(unitOfWorkFactory, nameof(unitOfWorkFactory));
            _access = access;
        }

        /// <summary>1.63.0: where employees « sans contrat » appear (Paramètres → Employés sans contrat).</summary>
        public WithoutContractRules Rules { get; set; } = WithoutContractRules.Defaults;

        private void Require() =>
            OptiPaie.Core.Security.AccessPolicy.Require(_access, OptiPaie.Core.Security.Permission.ManageCertificates);

        public Result<long> Save(WorkCertificate certificate)
        {
            Require();
            if (certificate == null)
            {
                return Result.Fail<long>("Aucune attestation.", "Certificate_Required");
            }

            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                Employee employee = uow.Employees.GetById(certificate.EmployeeId);
                if (employee == null)
                {
                    return Result.Fail<long>("Employé introuvable.", "Certificate_EmployeeNotFound");
                }

                if (certificate.Type == CertificateType.Custom && string.IsNullOrWhiteSpace(certificate.Body))
                {
                    return Result.Fail<long>("Le corps du document est obligatoire pour un document libre.", "Certificate_BodyRequired");
                }

                if (certificate.IssueDate == default(DateTime))
                {
                    certificate.IssueDate = DateTime.Today;
                }

                // 1.63.0: no attestation / certificat de travail and no attestation de salaire for an employee
                // « sans contrat », unless the customer's setting allows it. A free document (Custom) is not concerned.
                if (certificate.Id <= 0 && certificate.Type != CertificateType.Custom)
                {
                    WithoutContractRules rules = Rules ?? WithoutContractRules.Defaults;
                    bool salary = certificate.Type == CertificateType.SalaryCertificate;
                    bool allowed = salary ? rules.SalaryCertificateAllowed : rules.WorkCertificateAllowed;
                    if (!allowed && WithoutContractRules.IsWithoutContractNow(uow.Employees.GetContractKinds(employee.Id), employee, certificate.IssueDate))
                    {
                        return Result.Fail<long>(salary
                            ? "Cet employé est sans contrat : pas d'attestation de salaire (Paramètres → Employés sans contrat).\nهذا الموظف بدون عقد: لا شهادة أجر (الإعدادات ← الموظفون بدون عقد)."
                            : "Cet employé est sans contrat : pas d'attestation ni de certificat de travail (Paramètres → Employés sans contrat).\nهذا الموظف بدون عقد: لا شهادة عمل (الإعدادات ← الموظفون بدون عقد).",
                            "Certificate_WithoutContract");
                    }
                }

                if (certificate.Id > 0)
                {
                    WorkCertificate existing = uow.Certificates.GetById(certificate.Id);
                    if (existing == null)
                    {
                        return Result.Fail<long>("Attestation introuvable.", "Certificate_NotFound");
                    }

                    certificate.CreatedAtUtc = existing.CreatedAtUtc;
                    uow.Certificates.Update(certificate);
                    return Result.Ok(certificate.Id);
                }

                if (string.IsNullOrWhiteSpace(certificate.Reference))
                {
                    certificate.Reference = NextReference(uow, employee.CompanyId, certificate.Type, certificate.IssueDate.Year);
                }

                return Result.Ok(uow.Certificates.Insert(certificate));
            }
        }

        public Result Delete(long certificateId)
        {
            Require();
            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                uow.Certificates.SoftDelete(certificateId);
                return Result.Ok();
            }
        }

        public WorkCertificate Get(long certificateId)
        {
            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                return uow.Certificates.GetById(certificateId);
            }
        }

        public CertificateRenderModel BuildRender(long certificateId)
        {
            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                WorkCertificate certificate = uow.Certificates.GetById(certificateId);
                if (certificate == null) return null;

                Employee employee = uow.Employees.GetById(certificate.EmployeeId);
                if (employee == null) return null;

                Company company = uow.Companies.GetById(employee.CompanyId);

                // Seniority computed at the issue date, from the shared hire/exit dates.
                DateTime end = employee.ExitDate ?? certificate.IssueDate;
                int months = Math.Max(0, ((end.Year - employee.HireDate.Year) * 12) + end.Month - employee.HireDate.Month);
                if (end.Day < employee.HireDate.Day && months > 0) months--;

                // What the employee is actually paid: the latest ACTIVE payslip on or before the issue month.
                Payslip paid = null;
                PayrollRun paidRun = null;
                if (certificate.Type == CertificateType.SalaryCertificate)
                {
                    int issue = certificate.IssueDate.Year * 12 + certificate.IssueDate.Month;
                    foreach (Payslip p in uow.Payslips.GetByEmployee(employee.Id))
                    {
                        PayrollRun run = uow.PayrollRuns.GetById(p.RunId);
                        if (run == null) continue;
                        int period = run.PeriodYear * 12 + run.PeriodMonth;
                        if (period > issue) continue;
                        if (paidRun == null || period > paidRun.PeriodYear * 12 + paidRun.PeriodMonth) { paid = p; paidRun = run; }
                    }
                }

                return new CertificateRenderModel
                {
                    Certificate = certificate,
                    Employee = employee,
                    Company = company,
                    MonthlySalary = employee.BaseSalary,
                    PaidGross = paid?.SalaireBrut,
                    PaidNet = paid?.NetSalaire,
                    PaidYear = paidRun?.PeriodYear,
                    PaidMonth = paidRun?.PeriodMonth,
                    ShowSalary = OptiPaie.Core.Security.SalaryVisibility.CanSee(_access),
                    SeniorityYears = months / 12,
                    SeniorityMonths = months % 12
                };
            }
        }

        public IReadOnlyList<CertificateSummary> GetByEmployee(long employeeId)
        {
            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                return uow.Certificates.GetByEmployee(employeeId).Select(c => Summarise(uow, c)).ToList();
            }
        }

        public IReadOnlyList<CertificateSummary> GetByCompany(long companyId)
        {
            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                // 1.73.0 SPEED: the company's employees in one read (was one read per certificate)
                Dictionary<long, Employee> people = uow.Employees.GetByCompany(companyId, true).ToDictionary(x => x.Id);
                return uow.Certificates.GetByCompany(companyId).Select(c => Summarise(uow, c, people)).ToList();
            }
        }

        // -- internals ---------------------------------------------------------

        private static CertificateSummary Summarise(IUnitOfWork uow, WorkCertificate certificate, IReadOnlyDictionary<long, Employee> known = null)
        {
            Employee employee = known != null && known.TryGetValue(certificate.EmployeeId, out Employee k) ? k : uow.Employees.GetById(certificate.EmployeeId);

            return new CertificateSummary
            {
                CertificateId = certificate.Id,
                EmployeeId = certificate.EmployeeId,
                EmployeeName = employee == null ? null : (employee.LastNameFr + " " + employee.FirstNameFr).Trim(),
                Type = certificate.Type,
                Reference = certificate.Reference,
                IssueDate = certificate.IssueDate,
                Purpose = certificate.Purpose
            };
        }

        /// <summary>Builds a per-company, per-year reference such as "ATT-2026-0007".</summary>
        private static string NextReference(IUnitOfWork uow, long companyId, CertificateType type, int year)
        {
            int sequence = uow.Certificates.CountForCompanyYear(companyId, year) + 1;
            return Prefix(type) + "-" + year.ToString("0000", CultureInfo.InvariantCulture) + "-" +
                   sequence.ToString("0000", CultureInfo.InvariantCulture);
        }

        private static string Prefix(CertificateType type)
        {
            switch (type)
            {
                case CertificateType.WorkCertificate: return "ATT";
                case CertificateType.WorkExperience: return "CERT";
                case CertificateType.SalaryCertificate: return "SAL";
                default: return "DOC";
            }
        }
    }
}
