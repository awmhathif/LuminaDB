using System;
using System.Threading.Tasks;
using LuminaDB.Core.Tables;
using MySqlConnector;

namespace LuminaDB.App.ViewModels
{
    public sealed partial class NotebookViewModel
    {
        // Copy the server's exact DDL without touching the open editor or its execution session.
        internal async Task<string> ReadCreateFromMenuAsync(string database, SchemaTableItem item)
        {
            if (!_main.IsRunning || string.IsNullOrEmpty(database) || item == null) return null;
            using (var connection = await _server.OpenConnectionAsync(null))
            using (var command = new MySqlCommand("SHOW CREATE " + (item.Table.IsView ? "VIEW " : "TABLE ") +
                DdlBuilder.Q(database) + "." + DdlBuilder.Q(item.Name), connection) { CommandTimeout = 10 })
            using (var reader = await command.ExecuteReaderAsync())
                return await reader.ReadAsync() && !reader.IsDBNull(1) ? reader.GetString(1) : null;
        }
    }
}

