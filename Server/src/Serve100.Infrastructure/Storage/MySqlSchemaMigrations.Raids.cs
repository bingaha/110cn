using MySqlConnector;

namespace Serve100.Infrastructure.Storage;

internal static partial class MySqlSchemaMigrations
{
    private static async Task UpgradeRaidLedgersAsync(MySqlConnection db,
        IReadOnlyDictionary<string,(string Type,string? Engine)> present,int marked,bool preparing,bool explicitCloudUpgrade,CancellationToken token)
    {
        bool currentFormat = marked >= 11;
        var tables = currentFormat
            ? MySqlSchemaDefinition.RaidTables.Select(MySqlSchemaDefinition.RaidTableWithIdentity).ToArray()
            : MySqlSchemaDefinition.RaidTables;
        bool anchorPresent = present.ContainsKey(MySqlSchemaDefinition.RaidCharacterIdentities.Name);
        if (currentFormat && !anchorPresent && !preparing)
            throw new InvalidDataException("The marked raid character identity table is missing.");
        // Runtime acquisition never reaches this method. Only the stopped,
        // explicitly requested cloud maintenance command may extend an Active
        // old catalog; its backup/intent authorizes resuming a committed prefix.
        if(!preparing&&!explicitCloudUpgrade)
        {
            foreach (var table in tables)
                await ValidateRaidLedgerDefinitionAsync(db, table, anchorPresent && !currentFormat, token);
            return;
        }
        bool missing=false;
        foreach(var table in tables)
        {
            if(!present.ContainsKey(table.Name)){missing=true;continue;}
            if(missing)throw new InvalidDataException("Raid schema objects are not a recognized migration prefix.");
            await ValidateRaidLedgerDefinitionAsync(db, table, anchorPresent && !currentFormat, token);
        }
        // Validate every old table before the first new DDL, never repair old
        // player facts or change their definitions as part of the raid step.
        var latestByName = MySqlSchemaDefinition.ForModule("local-entry").ToDictionary(t => t.Name, StringComparer.Ordinal);
        foreach(var table in MySqlSchemaDefinition.PreRaidLocalEntry
            .Where(t => marked >= 16 || t.Name != "local_happy_points" || present.ContainsKey(t.Name))
            .Select(t => latestByName.TryGetValue(t.Name, out var latest) ? latest : t))
            if(!preparing||present.ContainsKey(table.Name))await MySqlSchemaValidator.ValidateTableAsync(db,table,token);
        if(preparing)return; // The common ordered CREATE loop first creates FK parents.
        foreach(var table in tables)
        {
            if(!present.ContainsKey(table.Name))await ExecuteAsync(db,table.CreateSql,token);
            await ValidateRaidLedgerDefinitionAsync(db, table, anchorPresent && !currentFormat, token);
        }
    }
}
