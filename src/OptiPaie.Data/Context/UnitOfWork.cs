using System;
using System.Data;
using System.Data.SQLite;
using OptiPaie.Core.Interfaces.Repositories;
using OptiPaie.Data.Online;
using OptiPaie.Data.Repositories;

namespace OptiPaie.Data.Context
{
    /// <summary>
    /// Owns a single SQLite connection and an optional transaction, and lazily
    /// exposes the repositories that share them. Multi-table operations are made
    /// atomic by wrapping them in <see cref="BeginTransaction"/>/<see cref="Commit"/>.
    /// Disposing rolls back any open transaction and closes the connection.
    /// </summary>
    internal sealed class UnitOfWork : IUnitOfWork, IHasSearch
    {
        private readonly SQLiteConnection _connection;
        private SQLiteTransaction _transaction;
        private bool _disposed;

        private ICompanyRepository _companies;
        private IEmployeeRepository _employees;
        private IPayrollElementRepository _payrollElements;
        private IEmployeeElementRepository _employeeElements;
        private IPayrollRunRepository _payrollRuns;
        private IPayslipRepository _payslips;
        private IPayrollDetailRepository _payrollDetails;
        private IArchiveDocumentRepository _archiveDocuments;
        private ILegalParameterRepository _legalParameters;
        private IAppSettingRepository _appSettings;
        private ILanguageRepository _languages;
        private IBackupRecordRepository _backupRecords;
        private IAttendanceRepository _attendance;
        private ILeaveRepository _leave;
        private ILeaveTypeRepository _leaveTypes;
        private IHolidayRepository _holidays;
        private ILeaveExtrasRepository _leaveExtras;
        private IWorkCalendarRepository _workCalendar;
        private ITimeClockRepository _timeClock;
        private ILoanRepository _loans;
        private IContractRepository _contracts;
        private IPerformanceRepository _performance;
        private IAssetRepository _assets;
        private IDepartmentRepository _departments;
        private ITrainingRepository _training;
        private IAtsRepository _ats;
        private IWorkCertificateRepository _certificates;
        private IAuditRepository _audit;
        private IUserRepository _users;
        private IDemoDataRepository _demoData;
        private IEmployeeBinRepository _employeeBin;
        private IPayPeriodRepository _payPeriods;

        // 1.54.0, online user's PC only: null on every other install, and then nothing below differs.
        private readonly IReplicaGate _gate;
        private readonly IDbConnection _replica;
        private ISQLiteSession _changes;

        public UnitOfWork(SQLiteConnection connection, IReplicaGate gate = null)
        {
            _connection = connection ?? throw new ArgumentNullException(nameof(connection));
            _gate = gate;
            if (gate != null) _replica = new ReplicaConnection(this);
        }

        /// <summary>What the repositories execute on.</summary>
        internal IDbConnection DbConnection => _replica ?? _connection;

        /// <summary>The shared open connection (used by the repositories).</summary>
        internal SQLiteConnection Connection => _connection;

        /// <summary>The active transaction, or null.</summary>
        internal SQLiteTransaction Transaction => _transaction;

        public ICompanyRepository Companies => _companies ?? (_companies = new CompanyRepository(this));
        public IEmployeeRepository Employees => _employees ?? (_employees = new EmployeeRepository(this));
        public IPayrollElementRepository PayrollElements => _payrollElements ?? (_payrollElements = new PayrollElementRepository(this));
        public IEmployeeElementRepository EmployeeElements => _employeeElements ?? (_employeeElements = new EmployeeElementRepository(this));
        public IPayrollRunRepository PayrollRuns => _payrollRuns ?? (_payrollRuns = new PayrollRunRepository(this));
        public IPayslipRepository Payslips => _payslips ?? (_payslips = new PayslipRepository(this));
        public IPayrollDetailRepository PayrollDetails => _payrollDetails ?? (_payrollDetails = new PayrollDetailRepository(this));
        public IArchiveDocumentRepository ArchiveDocuments => _archiveDocuments ?? (_archiveDocuments = new ArchiveDocumentRepository(this));
        public ILegalParameterRepository LegalParameters => _legalParameters ?? (_legalParameters = new LegalParameterRepository(this));
        public IAppSettingRepository AppSettings => _appSettings ?? (_appSettings = new AppSettingRepository(this));
        public ILanguageRepository Languages => _languages ?? (_languages = new LanguageRepository(this));
        public IBackupRecordRepository BackupRecords => _backupRecords ?? (_backupRecords = new BackupRecordRepository(this));
        public IAttendanceRepository Attendance => _attendance ?? (_attendance = new AttendanceRepository(this));

        public ILeaveRepository Leave => _leave ?? (_leave = new LeaveRepository(this));
        public ILeaveTypeRepository LeaveTypes => _leaveTypes ?? (_leaveTypes = new LeaveTypeRepository(this));
        public IHolidayRepository Holidays => _holidays ?? (_holidays = new HolidayRepository(this));
        public ILeaveExtrasRepository LeaveExtras => _leaveExtras ?? (_leaveExtras = new LeaveExtrasRepository(this));
        public IWorkCalendarRepository WorkCalendar => _workCalendar ?? (_workCalendar = new WorkCalendarRepository(this));
        public ITimeClockRepository TimeClock => _timeClock ?? (_timeClock = new TimeClockRepository(this));

        public ILoanRepository Loans => _loans ?? (_loans = new LoanRepository(this));

        public IContractRepository Contracts => _contracts ?? (_contracts = new ContractRepository(this));

        public IPerformanceRepository Performance => _performance ?? (_performance = new PerformanceRepository(this));

        public IAssetRepository Assets => _assets ?? (_assets = new AssetRepository(this));
        public IDepartmentRepository Departments => _departments ?? (_departments = new DepartmentRepository(this));

        public ITrainingRepository Training => _training ?? (_training = new TrainingRepository(this));

        public IAtsRepository Ats => _ats ?? (_ats = new AtsRepository(this));

        public IWorkCertificateRepository Certificates => _certificates ?? (_certificates = new WorkCertificateRepository(this));

        public IAuditRepository Audit => _audit ?? (_audit = new AuditRepository(this));

        // 1.73.0: the global search
        private ISearchRepository _search;
        public ISearchRepository Search => _search ?? (_search = new SearchRepository(this));

        public IUserRepository Users => _users ?? (_users = new UserRepository(this));
        public IDemoDataRepository DemoData => _demoData ?? (_demoData = new DemoDataRepository(this));
        public IEmployeeBinRepository EmployeeBin => _employeeBin ?? (_employeeBin = new EmployeeBinRepository(this));
        public IPayPeriodRepository PayPeriods => _payPeriods ?? (_payPeriods = new PayPeriodRepository(this));

        public void BeginTransaction()
        {
            if (_transaction != null)
            {
                throw new InvalidOperationException("A transaction is already in progress.");
            }

            _transaction = _connection.BeginTransaction();
            if (_gate != null) _changes = ReplicaChanges.Record(_connection);
        }

        public void Commit()
        {
            if (_transaction == null)
            {
                throw new InvalidOperationException("There is no transaction to commit.");
            }

            if (_gate != null)
            {
                byte[] changes = null;
                _changes?.CreateChangeSet(ref changes);
                StopRecording();
                if (changes != null && changes.Length > 0)
                {
                    // 1.68.0: the change goes into this PC's change log in the SAME transaction as the data: once the
                    // program says « saved », it is kept until the other side has it, whatever happens in between.
                    if (_gate is IChangeLogGate log) log.Record(_connection, _transaction, changes);
                    else _gate.Submit(changes); // throws = not accepted = not committed
                }
            }

            try
            {
                _transaction.Commit();
            }
            finally
            {
                _transaction.Dispose();
                _transaction = null;
            }
        }

        private void StopRecording()
        {
            _changes?.Dispose();
            _changes = null;
        }

        public void Rollback()
        {
            StopRecording();
            if (_transaction == null)
            {
                return;
            }

            try
            {
                _transaction.Rollback();
            }
            finally
            {
                _transaction.Dispose();
                _transaction = null;
            }
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            StopRecording();
            if (_transaction != null)
            {
                try
                {
                    _transaction.Rollback();
                }
                catch
                {
                    // Disposing must not throw; a failed rollback is non-recoverable here.
                }

                _transaction.Dispose();
                _transaction = null;
            }

            _connection.Dispose();
            _disposed = true;
        }
    }
}
