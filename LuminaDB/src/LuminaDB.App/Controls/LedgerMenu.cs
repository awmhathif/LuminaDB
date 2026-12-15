using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using ICSharpCode.AvalonEdit;
using LuminaDB.App.ViewModels;
using LuminaDB.App.Views;
using LuminaDB.Core;
using LuminaDB.Core.Admin;
using LuminaDB.Core.Sql;
using LuminaDB.Core.Tables;

namespace LuminaDB.App.Controls
{
    /// <summary>A single WPF context-menu bridge. The clicked target is captured before the menu opens;
    /// a right-click by itself never changes selection or performs an action.</summary>
    public static class LedgerMenu
    {
        public static readonly DependencyProperty KindProperty = DependencyProperty.RegisterAttached(
            "Kind", typeof(string), typeof(LedgerMenu), new PropertyMetadata(null, OnKindChanged));

        public static string GetKind(DependencyObject element) => (string)element.GetValue(KindProperty);
        public static void SetKind(DependencyObject element, string value) => element.SetValue(KindProperty, value);

        private static void OnKindChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (!(d is FrameworkElement f)) return;
            if (e.OldValue != null)
            {
                f.ContextMenuOpening -= Opening;
                f.ClearValue(FrameworkElement.ContextMenuProperty);
            }
            if (e.NewValue == null) return;
            f.ContextMenu = new ContextMenu { MaxWidth = 340 };
            f.ContextMenu.Closed += (s, _) => ((ContextMenu)s).Items.Clear();
            f.ContextMenuOpening += Opening;
        }

        private static DependencyObject Parent(DependencyObject d)
        {
            if (d is Visual || d is Visual3D) return VisualTreeHelper.GetParent(d) ?? LogicalTreeHelper.GetParent(d);
            if (d is FrameworkContentElement c) return c.Parent ?? ContentOperations.GetParent(c);
            return d == null ? null : LogicalTreeHelper.GetParent(d);
        }

        internal static T Ancestor<T>(DependencyObject d) where T : DependencyObject
        {
            for (; d != null; d = Parent(d)) if (d is T match) return match;
            return null;
        }

        private static FrameworkElement Owner(DependencyObject d)
        {
            for (; d != null; d = Parent(d))
                if (d is FrameworkElement f && GetKind(f) != null) return f;
            return null;
        }

        private static void Opening(object sender, ContextMenuEventArgs e)
        {
            var element = (FrameworkElement)sender;
            var source = e.OriginalSource as DependencyObject ?? element;
            if (Owner(source) != element) return;
            bool keyboard = e.CursorLeft < 0 && e.CursorTop < 0;
            Populate(element, source, keyboard);
            if (element.ContextMenu.Items.Count == 0) e.Handled = true;
        }

        /// <summary>Also used by the WPF integration smoke test to validate the real menu against an exact target.</summary>
        internal static void Populate(FrameworkElement element, DependencyObject source, bool keyboard)
        {
            var menu = element.ContextMenu;
            menu.Items.Clear();
            var main = Window.GetWindow(element)?.DataContext as MainViewModel;
            var view = Ancestor<UserControl>(element);
            var vm = view?.DataContext ?? main;
            var model = element.DataContext;
            var kind = GetKind(element);
            DataGridColumn column = null;
            if (element is DataGrid grid)
            {
                if (Ancestor<DataGridColumnHeader>(source) != null) return;
                var row = Ancestor<DataGridRow>(source);
                var cell = Ancestor<DataGridCell>(source);
                model = row != null && ItemsControl.ItemsControlFromItemContainer(row) == grid ? row.Item : null;
                column = cell?.Column;
                if (keyboard && model == null && grid.CurrentCell.IsValid)
                { model = grid.CurrentCell.Item; column = grid.CurrentCell.Column; }
            }
            else if (element is ItemsControl items)
            {
                var container = ItemsControl.ContainerFromElement(items, source);
                model = container == null ? null : items.ItemContainerGenerator.ItemFromContainer(container);
                if (keyboard && model == null && items is Selector list) model = list.SelectedItem;
            }

            var b = new Menu(menu, main);
            switch (kind)
            {
                case "today-db" when main != null && model is DatabaseSummary db:
                    b.Command("Open in Notebook", main.OpenDatabaseCommand, db.Name);
                    b.Task("Open in Tables", () => main.OpenDatabaseOnAsync("tables", db.Name), () => main.IsRunning);
                    b.Task("Open in Diagram", () => main.OpenDatabaseOnAsync("diagram", db.Name), () => main.IsRunning);
                    b.Task("Back up now", () => main.BackUpFromMenuAsync(db.Name), () => main.IsRunning);
                    b.Task("Export database…", () => main.ExportDatabaseFromMenuAsync(db.Name), () => main.IsRunning);
                    b.Copy("Copy database name", () => db.Name);
                    b.Do("Share database dump nearby.", () => main.ShareNearbyDatabase(db.Name), () => main.IsRunning);
                    b.Danger();
                    b.Do("Prepare DROP DATABASE in Notebook…", () => main.StageDropDatabaseFromMenu(db.Name),
                        () => main.CanStageDropFromMenu(db.Name), true);
                    break;
                case "today-connect" when main != null:
                    b.Command("Copy PHP connection", main.CopyPhpCommand);
                    b.Command("Copy connection URL", main.CopyUrlCommand);
                    b.Command("Open logs folder", main.OpenLogsCommand);
                    break;
                case "today-receipt" when model is ReceiptSlip receipt:
                    b.Copy("Copy receipt details", () => string.Join(Environment.NewLine,
                        new[] { receipt.Time + "  " + receipt.Title, receipt.Message }.Concat(receipt.Lines).Where(x => !string.IsNullOrEmpty(x))));
                    b.Command("Open logs folder", main?.OpenLogsCommand);
                    break;
                case "project" when vm is ProjectsViewModel projects && model is ProjectItem project:
                    Func<bool> projectLive = () => projects.Projects.Contains(project);
                    Func<bool> pickProject = () => {
                        if (!projectLive()) return false;
                        Run(projects.SelectProjectCommand, project);
                        return projects.Selected == project;
                    };
                    b.Target("Open in browser", pickProject, projects.OpenBrowserCommand, enabled: () => projectLive() && main?.WebRunning == true);
                    b.Target("Open in Explorer", pickProject, projects.OpenFolderCommand, enabled: projectLive);
                    var editor = projects.Editors.FirstOrDefault(x => x.Name.IndexOf("VS Code", StringComparison.OrdinalIgnoreCase) >= 0);
                    if (editor != null) b.Target("Open in " + editor.Name, pickProject, projects.OpenEditorCommand, editor, projectLive);
                    b.Target("Open database in Notebook", pickProject, projects.OpenDatabaseCommand, enabled: () => projectLive() && main?.IsRunning == true);
                    b.Target("Build Share Pack…", pickProject, projects.BuildPackCommand, enabled: projectLive);
                    if (main != null)
                    {
                        b.Do("Share project pack nearby.", () => main.ShareNearbyProject(project.Project, main.IsRunning, projects.StudentId), projectLive);
                        b.Do("Share Live Demo link nearby.", () => main.ShareNearbyDemo(project.Name),
                            () => main.Web?.Demo?.Project == project.Name);
                    }
                    b.Target("Open Demo controls", pickProject, projects.SelectPageCommand, projects.Pages.FirstOrDefault(x => x.Key == "share"), projectLive);
                    b.Copy("Copy project URL", () => main?.Web?.WebPort > 0 ? main.Web.HostUrl(project.Name) : "http://" + project.Name + ".localhost/");
                    b.Copy("Copy folder path", () => project.Project.Folder);
                    b.Danger();
                    b.Target("Delete project…", pickProject, projects.DeleteCommand, enabled: projectLive, danger: true);
                    break;
                case "project-log" when vm is ProjectsViewModel logs:
                    b.Text(element as TextBox);
                    b.Command("Open log file", logs.OpenLogFileCommand);
                    b.Danger(); b.Task("Clear log…", logs.ConfirmClearLogFromMenuAsync, () => logs.ClearLogCommand.CanExecute(null), true);
                    break;
                case "project-snapshot" when vm is ProjectsViewModel snaps && model is SnapshotRow snapshot:
                    b.Command("Open snapshots folder", snaps.OpenSnapshotsFolderCommand);
                    b.Command("Restore snapshot…", snaps.RestoreSnapshotCommand, snapshot);
                    b.Danger(); b.Command("Delete snapshot…", snaps.DeleteSnapshotCommand, snapshot, true);
                    break;
                case "sql-editor" when vm is NotebookViewModel book && element is TextEditor sql:
                    string selected = sql.SelectedText;
                    b.Command(string.IsNullOrWhiteSpace(selected) ? "Run statement" : "Run selection", book.RunCommand, gesture: "Ctrl+Enter");
                    b.Command("Run all", book.RunAllCommand);
                    b.Command("Tidy SQL", book.TidyCommand);
                    b.Do("Toggle line comments", () => ToggleComments(sql), () => !sql.IsReadOnly);
                    b.Command("Save as snippet…", book.SaveSnippetCommand);
                    if (main != null) b.Do("Share selected SQL nearby.", () => main.ShareNearbySql(selected), () => !string.IsNullOrWhiteSpace(selected));
                    b.Divide();
                    b.Routed("Cut", ApplicationCommands.Cut, sql.TextArea, "Ctrl+X");
                    b.Routed("Copy", ApplicationCommands.Copy, sql.TextArea, "Ctrl+C");
                    b.Routed("Paste", ApplicationCommands.Paste, sql.TextArea, "Ctrl+V");
                    b.Routed("Select all", ApplicationCommands.SelectAll, sql.TextArea, "Ctrl+A");
                    break;
                case "sql-table" when vm is NotebookViewModel bookTable && model is SchemaTableItem schema:
                    b.Command("Insert table name", bookTable.InsertNameCommand, DdlBuilder.Q(schema.Name));
                    b.Command("Insert SELECT (100 rows)", bookTable.InsertNameCommand, SelectSql(bookTable.CurrentDatabase, schema.Name));
                    b.Command("Show rows", bookTable.PeekCommand, schema);
                    b.Task("Open in Tables", () => main.OpenTableFromMenuAsync(bookTable.CurrentDatabase, schema.Name), () => main?.IsRunning == true);
                    var schemaDb = bookTable.CurrentDatabase;
                    b.Task("Copy CREATE statement", async () =>
                        b.CopyNow(await bookTable.ReadCreateFromMenuAsync(schemaDb, schema), "Copied CREATE SQL."),
                        () => main?.IsRunning == true && !string.IsNullOrEmpty(schemaDb));
                    b.Copy("Copy table name", () => schema.Name);
                    break;
                case "sql-column" when vm is NotebookViewModel bookColumn && model is ColumnSchema field:
                    b.Command("Insert column name", bookColumn.InsertNameCommand, DdlBuilder.Q(field.Name));
                    b.Copy("Copy column name", () => field.Name);
                    break;
                case "sql-sheet" when vm is NotebookViewModel sheets && model is NotebookSheet sheet:
                    b.Command("Open sheet", sheets.SelectSheetCommand, sheet);
                    b.Task("Rename tab…", () => sheets.RenameSheetFromMenuAsync(sheet),
                        () => sheets.Sheets.Contains(sheet) && sheets.NewSheetCommand.CanExecute(null));
                    b.Do("Duplicate sheet", () => sheets.DuplicateSheetFromMenu(sheet), () => sheets.Sheets.Contains(sheet) && sheets.NewSheetCommand.CanExecute(null));
                    b.Target("Save sheet", () => {
                        if (!sheets.Sheets.Contains(sheet) || !sheets.SelectSheetCommand.CanExecute(sheet)) return false;
                        Run(sheets.SelectSheetCommand, sheet); return sheets.CurrentSheet == sheet;
                    }, sheets.SaveCommand);
                    b.Copy("Copy sheet SQL", () => sheet.Document.Text);
                    if (sheet.CanClose) { b.Divide(); b.Command("Close sheet…", sheets.CloseSheetCommand, sheet); }
                    break;
                case "sql-result" when vm is NotebookViewModel results && model is DataRowView resultRow && element is DataGrid resultGrid:
                    AddGridCopy(b, resultGrid, resultRow, column, "Copy row");
                    if (ColumnKey(column) != null)
                        b.Do("Filter displayed result by this value", () => FilterResultFromMenu(resultGrid, resultRow, column, main));
                    if (resultGrid.ItemsSource is DataView activeFilter && !string.IsNullOrEmpty(activeFilter.RowFilter))
                        b.Do("Clear display filter", () => resultGrid.ItemsSource = resultRow.Row.Table.DefaultView);
                    b.Divide();
                    b.Command("Export result as CSV…", results.ExportResultCommand, "csv");
                    b.Command("Export result as Excel…", results.ExportResultCommand, "excel");
                    b.Command("Export result as JSON…", results.ExportResultCommand, "json");
                    break;
                case "tables-index" when vm is TablesViewModel tables && model is IndexEntry index:
                    b.Command("Open " + (index.Kind == DbObjectKind.Table ? "rows" : "object"), tables.OpenEntryCommand, index);
                    if (index.Kind == DbObjectKind.Table)
                        b.Task("Open structure", () => tables.OpenStructureFromMenuAsync(index), () => tables.CanAct);
                    if (index.Kind == DbObjectKind.Table)
                        b.Task("Open table operations", () => tables.OpenOperationsFromMenuAsync(index), () => tables.CanAct);
                    b.Copy("Copy object name", () => index.Name);
                    if (index.Kind == DbObjectKind.Table || index.Kind == DbObjectKind.View)
                        b.Copy("Copy SELECT", () => SelectSql(tables.Database, index.Name));
                    break;
                case "tables-row" when element is DataGrid rowsGrid && element.DataContext is RowsPage rows && model is DataRowView dataRow:
                    AddGridCopy(b, rowsGrid, dataRow, column, "Copy displayed row");
                    var table = rows.Table;
                    var data = rows.Data;
                    var key = rows.KeyOf(dataRow);
                    Func<bool> current = () => table != null && rows.Table == table && rows.Data == data &&
                        rowsGrid.Items.Contains(dataRow);
                    var fieldValue = CellValue(dataRow, column);
                    var fieldName = column?.SortMemberPath;
                    if (!string.IsNullOrEmpty(fieldName))
                        b.Task("Filter by this value", () => rows.FilterFromMenuAsync(fieldName, fieldValue), () =>
                            current() && (fieldValue == null || fieldValue.Length < 300) && rows.ApplyFiltersCommand.CanExecute(null));
                    if (key != null)
                    {
                        b.Task("Copy row as INSERT", async () => {
                            var insert = await rows.InsertFromMenuAsync(key);
                            if (!string.IsNullOrEmpty(insert)) b.CopyNow(insert, "Copied INSERT SQL.");
                        }, () => current() && rows.EditRowCommand.CanExecute(key));
                        b.Divide();
                        b.Target("Edit row…", current, rows.EditRowCommand, key, () => current() && rows.EditRowCommand.CanExecute(key));
                        b.Target("Duplicate row…", current, rows.DuplicateRowCommand, key, () => current() && rows.DuplicateRowCommand.CanExecute(key));
                        if (table?.Columns.Any(c => c.Name == fieldName && c.Nullable && !c.IsGenerated) == true)
                            b.Task("Set cell to NULL in editor…", () => rows.StageNullFromMenuAsync(key, fieldName),
                                () => current() && rows.EditRowCommand.CanExecute(key));
                        var keys = rowsGrid.SelectedItems.Contains(dataRow)
                            ? rowsGrid.SelectedItems.OfType<DataRowView>().Select(rows.KeyOf).Where(k => k != null).ToList()
                            : new List<IDictionary<string, string>> { key };
                        b.Danger(); b.Target(keys.Count > 1 ? "Delete " + keys.Count + " selected rows…" : "Delete this row…", current,
                            rows.DeleteRowsCommand, keys, () => current() && rows.DeleteRowsCommand.CanExecute(keys), true);
                    }
                    break;
                case "diagram-card" when vm is DiagramViewModel diagram && model is DiagramCard card:
                    Func<bool> cardLive = () => diagram.Cards.Contains(card) && !diagram.IsEditing;
                    Func<bool> pickCard = () => { if (!cardLive()) return false; diagram.Selected = card; return diagram.Selected == card; };
                    b.Target("Edit table…", pickCard, diagram.EditCommand, enabled: cardLive);
                    b.Target("Open in Tables", pickCard, diagram.OpenInTablesCommand, enabled: () => cardLive() && main?.IsRunning == true && !card.IsNew);
                    b.Copy("Copy CREATE TABLE", () => DdlBuilder.Create(card.Table.Design));
                    b.Target("Hide from diagram", pickCard, diagram.HideCommand, enabled: cardLive);
                    b.Danger(); b.Target(card.IsDropped ? "Undo pending drop" : "Mark table for drop…", pickCard, diagram.DropCommand,
                        enabled: cardLive, danger: true);
                    break;
                case "diagram-canvas" when vm is DiagramViewModel canvas:
                    b.Command("New table…", canvas.NewTableCommand);
                    b.Command("Auto-arrange", canvas.ArrangeCommand);
                    if (view is DiagramView diagramView) b.Do("Fit to window", diagramView.FitFromMenu, () => canvas.HasTables);
                    b.Divide();
                    foreach (var format in new[] { "png", "svg", "pdf", "sql" })
                        b.Command("Export " + format.ToUpperInvariant() + "…", canvas.ExportCommand, format);
                    var lastDiagram = canvas.LastExport;
                    if (main != null) b.Do("Share last diagram export nearby.", () => main.ShareNearbyFile(lastDiagram), () => !string.IsNullOrEmpty(lastDiagram));
                    break;
                case "import-file" when vm is ImportViewModel imports && model is ExportFileLine file:
                    b.Command("Show in Explorer", imports.ShowFileCommand, file);
                    b.Copy("Copy file path", () => file.Path);
                    if (main != null) b.Do("Share nearby.", () => main.ShareNearbyFile(file.Path));
                    break;
                case "import-problem" when model is ProblemLine problem:
                    b.Copy("Copy problem details", () => string.Join(Environment.NewLine, new[] { problem.LineText, problem.Headline, problem.Text, problem.Server }
                        .Where(x => !string.IsNullOrEmpty(x))));
                    if (!string.IsNullOrEmpty(problem.Server)) b.Copy("Copy server message", () => problem.Server);
                    break;
                case "user-account" when vm is UsersViewModel users && model is AccountRow account:
                    var id = SqlText(account.Account.User) + "@" + SqlText(account.Account.Host);
                    b.Command("Open account", users.SelectCommand, account);
                    b.Copy("Copy account name", () => account.Account.IsRole ? account.Name : account.Name + "@" + account.Account.Host);
                    b.Copy("Copy SHOW GRANTS", () => "SHOW GRANTS FOR " + (account.Account.IsRole ? SqlLexer.Quote(account.Name) : id) + ";");
                    Func<bool> userLive = () => users.Accounts.Contains(account) && !account.Account.IsSystem;
                    Func<bool> pickUser = () => { if (!userLive()) return false; Run(users.SelectCommand, account); return users.Selected == account.Account; };
                    if (!account.Account.IsRole)
                    {
                        b.Target("Change password…", pickUser, users.PasswordCommand, enabled: userLive);
                        b.Target(account.Account.IsLocked ? "Unlock account…" : "Lock account…", pickUser, users.LockCommand, enabled: userLive);
                    }
                    b.Danger(); b.Target(account.Account.IsRole ? "Delete role…" : "Delete account…", pickUser, users.DropCommand, enabled: userLive, danger: true);
                    break;
                case "user-grant" when vm is UsersViewModel grants && model is GrantLine grant:
                    var grantOwner = grants.Selected;
                    b.Copy("Copy privilege details", () => grant.Place + ": " + grant.What);
                    b.Target("Stage removal of grant", () => grants.Selected == grantOwner && grants.Lines.Contains(grant),
                        grants.RemoveLineCommand, grant, () => grants.RemoveLineCommand.CanExecute(grant));
                    break;
                case "server-connection" when vm is ServerViewModel server && model is ServerConnection connection:
                    if (!string.IsNullOrWhiteSpace(connection.Query)) b.Copy("Copy query", () => connection.Query);
                    b.Danger();
                    b.Target("Stop query…", () => server.Connections.Contains(connection), server.KillQueryCommand, connection,
                        () => !string.IsNullOrEmpty(connection.Query) && server.KillQueryCommand.CanExecute(connection), true);
                    b.Target("Disconnect…", () => server.Connections.Contains(connection), server.KillCommand, connection,
                        () => server.KillCommand.CanExecute(connection), true);
                    break;
                case "server-variable" when vm is ServerViewModel variables && model is VariableRow variable:
                    b.Copy("Copy variable name", () => variable.Name);
                    b.Copy("Copy variable value", () => variable.Variable.Value ?? "");
                    b.Target("Forget saved value…", () => {
                        if (!variables.Variables.Contains(variable)) return false;
                        variables.SelectedVariable=variable; return variables.SelectedVariable==variable;
                    }, variables.ForgetCommand, enabled: () => variable.IsSaved);
                    break;
                case "server-log" when vm is ServerViewModel serverLog:
                    b.Text(element as TextBox);
                    b.Command("Refresh log", serverLog.RefreshLogCommand);
                    b.Command("Show log file", serverLog.OpenLogFileCommand);
                    break;
                case "server-console" when vm is ServerViewModel console:
                    b.Text(element as TextBox);
                    b.Command("Clear console output", console.ConsoleClearCommand);
                    break;
                case "doctor-item" when vm is DoctorViewModel doctor && model is DoctorItem check:
                    b.Copy("Copy diagnostic details", () => check.Title + Environment.NewLine + check.Text);
                    if (check.HasFix) b.Command("Run fix…", check.FixCommand);
                    b.Command("Open logs folder", doctor.OpenLogsCommand);
                    break;
                case "backup-db" when vm is BackupsViewModel backups && model is BackupDatabase backupDb:
                    b.Command("Show backups", backups.SelectDatabaseCommand, backupDb);
                    b.Task("Back up now", () => main.BackUpFromMenuAsync(backupDb.Name), () => main?.IsRunning == true && backupDb.Exists);
                    b.Copy("Copy database name", () => backupDb.Name);
                    break;
                case "backup-file" when vm is BackupsViewModel backupFiles && model is BackupRow dump:
                    b.Command("Show SQL file", backupFiles.ShowFileCommand, dump);
                    if (main != null) b.Do("Share backup nearby.", () => main.ShareNearbyFile(dump.Info.SqlFile));
                    b.Copy("Copy SQL file path", () => dump.Info.SqlFile);
                    b.Command("Restore backup…", backupFiles.RestoreCommand, dump);
                    b.Danger(); b.Command("Delete backup…", backupFiles.DeleteCommand, dump, true);
                    break;
                case "backup-snapshot" when vm is BackupsViewModel backupSnaps && model is SnapshotListRow snap:
                    b.Command("Open in Projects", backupSnaps.OpenProjectCommand, snap);
                    b.Copy("Copy snapshot details", () => snap.Project + " · " + snap.When + " · " + snap.Holds);
                    break;
                case "mail-item" when vm is MailViewModel mail && model is MailItem message:
                    b.Command("Open message", mail.SelectCommand, message);
                    b.Do(message.IsUnread ? "Mark as read" : "Mark as unread", () => mail.ToggleReadFromMenu(message),
                        () => mail.Messages.Contains(message));
                    b.Copy("Copy subject", () => message.Subject);
                    b.Copy("Copy sender", () => message.From);
                    b.Copy("Copy plain text", () => mail.FromMenu(message, false));
                    b.Copy("Copy raw source", () => mail.FromMenu(message, true));
                    b.Do("Save message as .eml…", () => mail.SaveMessageFromMenu(message), () => mail.Messages.Contains(message));
                    b.Danger(); b.Task("Delete message…", () => mail.DeleteFromMenuAsync(message), () => mail.Messages.Contains(message), true);
                    break;
                case "mail-file" when vm is MailViewModel mailFiles && model is AttachmentRow attachment:
                    b.Command("Save attachment…", mailFiles.SaveAttachmentCommand, attachment);
                    b.Copy("Copy file name", () => attachment.FileName);
                    break;
                case "text":
                    b.Text(element as TextBox);
                    break;
                case "settings-tools" when vm is SettingsViewModel tools:
                    b.Command("Copy tools path", tools.CopyToolsCommand);
                    b.Command("Open tools folder", tools.OpenToolsCommand);
                    break;
                case "settings-data" when vm is SettingsViewModel settings:
                    b.Copy("Copy data folder path", () => settings.DataFolder);
                    b.Command("Open data folder", settings.OpenDataCommand);
                    break;
                case "binder" when main != null && model is LuminaDB.App.ViewModels.Section section:
                    b.Command("Open " + section.Title, main.SelectSection, section.Key);
                    b.Copy("Copy keyboard shortcut", () => section.FKeyText);
                    b.Command("Open logs folder", main.OpenLogsCommand);
                    break;
            }
            b.Finish();
        }

        private static void ToggleComments(TextEditor editor)
        {
            var doc = editor.Document;
            if (doc == null || doc.TextLength == 0) return;
            int start = editor.SelectionStart;
            int end = Math.Min(doc.TextLength, start + Math.Max(0, editor.SelectionLength - 1));
            var lines = new List<(int Offset, int Length, string Text)>();
            for (var line = doc.GetLineByOffset(start); line != null && line.Offset <= end; line = line.NextLine)
            {
                var text = doc.GetText(line.Offset, line.Length);
                int indent = text.Length - text.TrimStart(' ', '\t').Length;
                if (indent < text.Length) lines.Add((line.Offset + indent, line.Length - indent, text.Substring(indent)));
            }
            if (lines.Count == 0) return;
            bool remove = lines.All(l => l.Text == "--" || l.Text.StartsWith("-- ", StringComparison.Ordinal));
            doc.BeginUpdate();
            try
            {
                for (int i = lines.Count - 1; i >= 0; --i)
                {
                    var line = lines[i];
                    if (remove) doc.Remove(line.Offset, Math.Min(line.Length, 3));
                    else doc.Insert(line.Offset, "-- ");
                }
            }
            finally { doc.EndUpdate(); }
        }

        private static void FilterResultFromMenu(DataGrid grid, DataRowView row, DataGridColumn column, MainViewModel main)
        {
            var key = ColumnKey(column);
            var table = row.Row.Table;
            if (key == null || !table.Columns.Contains(key) || !grid.Items.Contains(row)) return;
            var name = "[" + key.Replace("\\", "\\\\").Replace("]", "\\]") + "]";
            var text = row[key] as string;
            var view = new DataView(table) { RowFilter = text == null ? name + " IS NULL" : name + " = '" + text.Replace("'", "''") + "'" };
            grid.ItemsSource = view;
            main?.Toast("Result view filtered. Exports still include all rows.");
        }

        private static string SqlText(string value) => "'" + (value ?? "").Replace("\\", "\\\\").Replace("'", "''") + "'";

        private static string SelectSql(string db, string name) => "SELECT * FROM " +
            (string.IsNullOrEmpty(db) ? "" : DdlBuilder.Q(db) + ".") + DdlBuilder.Q(name) + " LIMIT 100;";

        private static string ColumnKey(DataGridColumn column)
        {
            string path = (column?.ClipboardContentBinding as Binding)?.Path?.Path;
            return path != null && path.Length >= 3 && path[0] == '[' && path[path.Length - 1] == ']' ?
                path.Substring(1, path.Length - 2) : null;
        }

        private static string CellValue(DataRowView row, DataGridColumn column)
        {
            var key = ColumnKey(column);
            return key != null && row.Row.Table.Columns.Contains(key) ? row[key] as string : null;
        }

        private static void AddGridCopy(Menu menu, DataGrid grid, DataRowView row, DataGridColumn column, string label)
        {
            var fields = grid.Columns.Where(c => c.Visibility == Visibility.Visible && ColumnKey(c) != null)
                .OrderBy(c => c.DisplayIndex)
                .Select(c => new KeyValuePair<string, string>((c.Header as GridHeader)?.Name ?? ColumnKey(c), CellValue(row, c)))
                .ToArray();
            if (ColumnKey(column) != null) menu.Copy("Copy cell", () => CellValue(row, column) ?? "NULL");
            if (fields.Length == 0) return;
            menu.Copy(label + " as CSV", () => MenuCopyFormat.Csv(fields.Select(x => x.Value)));
            menu.Copy(label + " as JSON", () => MenuCopyFormat.Json(fields));
        }

        private static void Run(ICommand command, object parameter = null)
        { if (command?.CanExecute(parameter) == true) command.Execute(parameter); }

        private sealed class Menu
        {
            private readonly ContextMenu _menu;
            private readonly MainViewModel _main;
            public Menu(ContextMenu menu, MainViewModel main) { _menu = menu; _main = main; }
            public void Command(string label, ICommand command, object parameter = null, bool danger = false, string gesture = null)
            {
                if (command == null) return;
                var item = new MenuItem { Header = label, Command = command, CommandParameter = parameter, InputGestureText = gesture ?? "" };
                if (danger) item.SetResourceReference(Control.ForegroundProperty, "Red");
                _menu.Items.Add(item);
            }
            public void Routed(string label, RoutedCommand command, IInputElement target, string gesture)
            {
                _menu.Items.Add(new MenuItem { Header = label, Command = command, CommandTarget = target, InputGestureText = gesture });
            }
            public void Do(string label, Action action, Func<bool> can = null, bool danger = false) =>
                Command(label, new RelayCommand(() =>
                {
                    try { action(); }
                    catch (Exception ex) { AppLog.Error("menu " + label, ex); _main?.Toast("That action couldn't finish."); }
                }, can), danger: danger);
            public void Task(string label, Func<Task> action, Func<bool> can = null, bool danger = false) =>
                Command(label, new AsyncCommand(async () =>
                {
                    try { await action(); }
                    catch (Exception ex) { AppLog.Error("menu " + label, ex); _main?.Toast("That action couldn't finish."); }
                }, can), danger: danger);
            public void Target(string label, Func<bool> prepare, ICommand r, object p = null, Func<bool> enabled = null, bool danger = false) =>
                Do(label, () => { if (prepare()) Run(r, p); }, enabled, danger);
            public void CopyNow(string value, string message)
            { if (value != null) _main?.CopyText(value, message); }
            public void Copy(string label, Func<string> value, Func<bool> can = null) => Do(label, () => CopyNow(value(), "Copied."), can);
            public void Text(TextBox text)
            {
                if (text == null) return;
                if (text.SelectionLength > 0) Copy("Copy selection", () => text.SelectedText);
                Copy("Copy all", () => text.Text, () => text.Text.Length > 0);
                Routed("Select all", ApplicationCommands.SelectAll, text, "Ctrl+A");
            }
            public void Divide()
            { if (_menu.Items.Count > 0 && !(_menu.Items[_menu.Items.Count - 1] is Separator)) _menu.Items.Add(new Separator()); }
            public void Danger() => Divide();
            public void Finish()
            { if (_menu.Items.Count > 0 && _menu.Items[_menu.Items.Count - 1] is Separator) _menu.Items.RemoveAt(_menu.Items.Count - 1); }
        }
    }
}
