using MySqlConnector;

namespace Serve100.Infrastructure.Storage;

internal static partial class MySqlSchemaMigrations
{
    private static async Task UpgradeClient110OptionsAsync(MySqlConnection db,
        IReadOnlyDictionary<string,(string Type,string? Engine)> present,MySqlTableDefinition[] prior,
        MySqlStoragePhase phase,bool maintenance,CancellationToken token)
    {
        using var version=new MySqlCommand("SELECT format_version FROM s9a1_storage_state WHERE singleton=1",db);
        int marked=Convert.ToInt32(await version.ExecuteScalarAsync(token));
        if(marked<10&&phase==MySqlStoragePhase.Active&&!maintenance)
            throw new InvalidDataException("Client110 game options format 10 requires explicit stopped database maintenance");

        var table=MySqlSchemaDefinition.Client110Options;
        if(!present.ContainsKey(table.Name))
        {
            if(phase==MySqlStoragePhase.Preparing)return;
            if(marked>=10)throw new InvalidDataException("The recorded client110 game options table is missing");
            foreach(var definition in prior)await MySqlSchemaValidator.ValidateTableAsync(db,definition,token);
            await ExecuteAsync(db,table.CreateSql,token);
        }
        try
        {
            await MySqlSchemaValidator.ValidateTableAsync(db,table,token);
        }
        catch(InvalidDataException)
        {
            if(marked>=17)throw new InvalidDataException("The recorded client110 game options table does not match format 17");
            await MySqlSchemaValidator.ValidateTableAsync(db,MySqlSchemaDefinition.Client110Options506,token);
            await ExecuteAsync(db,"UPDATE `local_account_client110_options` SET `game_options`='' WHERE length(`game_options`)<>0",token);
            await ExecuteAsync(db,"""
                ALTER TABLE `local_account_client110_options`
                    MODIFY COLUMN `game_options` varbinary(510) NOT NULL,
                    DROP CHECK `ck_client110_options_length`,
                    ADD CONSTRAINT `ck_client110_options_length` CHECK ((length(`game_options`) in (0,510)))
                """,token);
            await MySqlSchemaValidator.ValidateTableAsync(db,table,token);
        }
        if(marked<10)
        {
            using var rows=new MySqlCommand("SELECT EXISTS(SELECT 1 FROM local_account_client110_options)",db);
            if(Convert.ToInt32(await rows.ExecuteScalarAsync(token))!=0)
                throw new InvalidDataException("An unfinished client110 game options upgrade cannot contain saved data");
        }
    }
}
