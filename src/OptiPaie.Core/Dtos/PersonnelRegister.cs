using System;
using OptiPaie.Core.Enums;

namespace OptiPaie.Core.Dtos
{
    /// <summary>One line of the « Registre du personnel » (1.53.0), in hiring order, from existing data only.</summary>
    public sealed class PersonnelRegisterRow
    {
        public int Order { get; set; }
        public long EmployeeId { get; set; }
        public string NameFr { get; set; }
        public string NameAr { get; set; }
        public DateTime? BirthDate { get; set; }
        public string BirthPlace { get; set; }

        /// <summary>The employee's « Catégorie » field — to be confirmed by the user as the register's « qualification ».</summary>
        public string Qualification { get; set; }
        public string Post { get; set; }
        public DateTime HireDate { get; set; }
        public ContractType ContractType { get; set; }
        public DateTime? ExitDate { get; set; }

        /// <summary>The reason typed when the contract was terminated (last line of its notes); null when none was typed.</summary>
        public string ExitReason { get; set; }
    }
}
