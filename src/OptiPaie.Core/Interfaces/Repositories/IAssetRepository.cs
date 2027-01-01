using System.Collections.Generic;
using OptiPaie.Core.Entities;

namespace OptiPaie.Core.Interfaces.Repositories
{
    /// <summary>
    /// Persistence for assets and their assignments. Assets are company-scoped; their
    /// assignments reference the shared Employees table — the employee is never copied.
    /// </summary>
    public interface IAssetRepository
    {
        Asset GetById(long id);

        /// <summary>Assets of a company.</summary>
        IEnumerable<Asset> GetByCompany(long companyId);

        /// <summary>Number of currently-assigned assets of a company, in one COUNT query.</summary>
        int CountAssigned(long companyId);

        long Insert(Asset asset);

        void Update(Asset asset);

        void SoftDelete(long id);

        // -- assignments -------------------------------------------------------

        AssetAssignment GetAssignmentById(long id);

        /// <summary>The open (not-yet-returned) assignment of an asset, or null.</summary>
        AssetAssignment GetOpenAssignment(long assetId);

        /// <summary>1.73.0: every open assignment of one company's assets in ONE read, oldest row first.</summary>
        IEnumerable<AssetAssignment> GetOpenAssignmentsByCompany(long companyId);

        /// <summary>Assignment history of one asset, most recent first.</summary>
        IEnumerable<AssetAssignment> GetAssignmentsByAsset(long assetId);

        /// <summary>Open assignments of one employee (what they currently hold).</summary>
        IEnumerable<AssetAssignment> GetOpenAssignmentsByEmployee(long employeeId);

        /// <summary>Every assignment of one employee, open or returned, most recent first.</summary>
        IEnumerable<AssetAssignment> GetAssignmentsByEmployee(long employeeId);

        long InsertAssignment(AssetAssignment assignment);

        void UpdateAssignment(AssetAssignment assignment);
    }
}
