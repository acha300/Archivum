using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;

namespace OrganizadorArchivos;

/// <summary>
/// Mover o copiar la carpeta principal: elegir destino → copiar y verificar (con progreso) →
/// usar el destino → (si es mover) borrar el origen como paso aparte, con confirmación.
/// </summary>
public partial class MoveRootWindow : Window
{
    readonly string source;
    string? destRoot;
    RootMover.Check? check;
    MoveJournal? journal;
    CancellationTokenSource? cts;
    bool working;
    int checkVersion;

    /// <summary>Si quedó usando el destino, su ruta (la ventana principal abre esa biblioteca).</summary>
    public string? NewRoot { get; private set; }

    public MoveRootWindow(string sourceRoot)
    {
        InitializeComponent();
        source = Path.TrimEndingDirectorySeparator(sourceRoot);
        SourceText.Text = source;
        ShowSetup();
    }

    /// <summary>Retomar un traslado guardado (al abrir la app).</summary>
    public static MoveRootWindow Resume(MoveJournal j)
    {
        var w = new MoveRootWindow(j.Source);
        w.journal = j;
        w.destRoot = j.Dest;
        w.DestBox.Text = j.Dest;
        (j.Move ? w.ModeMove : w.ModeCopy).IsChecked = true;
        if (j.Phase == MoveJournal.PhaseVerified)
            w.Loaded += (_, _) => w.AfterVerified(alreadySwitched: true);
        else
            w.Loaded += (_, _) => w.StartCopy();
        return w;
    }

    bool Move => ModeMove.IsChecked == true;

    // ---------- 1) Elegir destino ----------

    void ShowSetup()
    {
        SetupPanel.Visibility = Visibility.Visible;
        ProgressPanel.Visibility = Visibility.Collapsed;
        ResultPanel.Visibility = Visibility.Collapsed;
        Buttons(("Cancelar", ButtonKind.Normal, () => Close()),
                (Move ? "Empezar a mover" : "Empezar a copiar", ButtonKind.Primary, StartCopy));
        UpdateStartButton();
    }

    void Mode_Checked(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || SetupPanel.Visibility != Visibility.Visible) return;
        ShowSetup();
        ShowCheck();
    }

    void Pick_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = "Elige dónde poner la carpeta principal" };
        if (dlg.ShowDialog(this) != true) return;
        var dest = RootMover.DestRootFor(dlg.FolderName);
        if (RootMover.CanUseAsDest(dlg.FolderName))
        {
            var answer = AppDialog.Show(this, $"{dlg.FolderName}\n\n¿Los archivos van directamente en esta carpeta, o en una carpeta «{LibraryService.ProjectFolderName}» dentro de ella?",
                "Destino", MessageBoxButton.YesNoCancel, MessageBoxImage.Question, "Usar esta carpeta", $"Crear «{LibraryService.ProjectFolderName}»");
            if (answer == MessageBoxResult.Cancel) return;
            if (answer == MessageBoxResult.Yes) dest = Path.TrimEndingDirectorySeparator(dlg.FolderName);
        }
        destRoot = dest;
        DestBox.Text = destRoot;
        RunCheck();
    }

    async void RunCheck()
    {
        if (destRoot == null) return;
        int v = ++checkVersion;
        check = null;
        CheckText.Foreground = (Brush)FindResource("Muted");
        CheckText.Text = "Revisando el destino y contando los archivos…";
        UpdateStartButton();
        var dest = destRoot;
        var c = await Task.Run(() => RootMover.Prepare(source, dest));
        if (v != checkVersion) return;
        check = c;
        journal = c.Existing;
        ShowCheck();
    }

    void ShowCheck()
    {
        if (check == null) return;
        if (check.Problem != null)
        {
            CheckText.Foreground = (Brush)FindResource("Danger");
            CheckText.Text = check.Problem;
        }
        else
        {
            CheckText.Foreground = (Brush)FindResource("Text");
            var resume = check.Existing != null
                ? $"\nHay un traslado a medias hacia este destino: se retoma ({check.Existing.VerifiedCount:N0} archivos ya verificados)."
                : "";
            CheckText.Text =
                $"{check.Files:N0} archivos · {RootMover.Fmt(check.Bytes)} en total\n" +
                $"Espacio libre en el destino: {RootMover.Fmt(check.FreeBytes)} (se necesitan {RootMover.Fmt(check.NeededBytes)} con margen)\n" +
                $"Tiempo estimado: {RootMover.FmtTime(check.Estimate)} (se ajusta al empezar)" + resume +
                (Move ? "\n\nEl origen no se borra hasta que todo esté copiado y verificado, y te lo preguntará antes." : "");
        }
        UpdateStartButton();
    }

    void UpdateStartButton()
    {
        if (ButtonsPanel.Children.Count > 1 && ButtonsPanel.Children[^1] is Button b)
            b.IsEnabled = check != null && check.Problem == null;
    }

    // ---------- 2) Copiar y verificar ----------

    async void StartCopy()
    {
        if (destRoot == null) return;
        var move = Move;
        SetupPanel.Visibility = Visibility.Collapsed;
        ResultPanel.Visibility = Visibility.Collapsed;
        ProgressPanel.Visibility = Visibility.Visible;
        ProgressTitle.Text = move ? "Moviendo la carpeta principal…" : "Copiando la carpeta principal…";
        ProgressRoute.Text = $"{source}  →  {destRoot}";
        FilesText.Text = BytesText.Text = "…";
        EtaText.Text = "calculando…";
        CurrentText.Text = "Preparando la lista de archivos…";
        Buttons(("Cancelar", ButtonKind.Normal, CancelCopy));

        working = true;
        cts = new CancellationTokenSource();
        var token = cts.Token;
        var dest = destRoot;
        var existing = journal;
        DateTime started = DateTime.Now;
        long startBytes = -1;
        var progress = new Progress<RootMover.Progress>(p =>
        {
            if (startBytes < 0) { startBytes = p.Bytes; started = DateTime.Now; }
            Bar.Value = p.TotalBytes > 0 ? 1000.0 * p.Bytes / p.TotalBytes : (p.Total > 0 ? 1000.0 * p.Done / p.Total : 0);
            FilesText.Text = $"{p.Done:N0} de {p.Total:N0}";
            BytesText.Text = $"{RootMover.Fmt(p.Bytes)} de {RootMover.Fmt(p.TotalBytes)}";
            var secs = (DateTime.Now - started).TotalSeconds;
            var rate = secs > 2 ? (p.Bytes - startBytes) / secs : 0;
            EtaText.Text = rate > 0 ? RootMover.FmtTime(TimeSpan.FromSeconds((p.TotalBytes - p.Bytes) / rate))
                         : p.Done >= p.Total ? "—" : "calculando…";
            CurrentText.Text = p.Current.Length > 0 ? p.Current : "";
        });

        string? fatal = null;
        bool cancelled = false;
        try
        {
            journal = await Task.Run(() =>
            {
                var check2 = RootMover.Prepare(source, dest);
                if (check2.Problem != null) throw new InvalidOperationException(check2.Problem);
                var j = RootMover.Plan(source, dest, move, existing ?? check2.Existing);
                SavePending(dest);
                RootMover.CopyAll(j, progress, token);
                return j;
            });
        }
        catch (OperationCanceledException) { cancelled = true; journal ??= MoveJournal.Load(dest); }
        catch (Exception ex) { fatal = ex.Explain(); journal ??= MoveJournal.Load(dest); }
        finally { working = false; }

        if (fatal != null) { ShowStopped("No se pudo continuar", fatal, isError: true); return; }
        if (cancelled || journal == null) { ShowStopped("Traslado en pausa", null, isError: false); return; }

        if (!journal.AllVerified) { ShowErrors(); return; }
        AfterVerified(alreadySwitched: false);
    }

    void CancelCopy()
    {
        if (cts == null || cts.IsCancellationRequested) return;
        cts.Cancel();
        CurrentText.Text = "Cancelando… (termina el archivo actual)";
        ButtonsPanel.IsEnabled = false;
    }

    /// <summary>Recordar en los ajustes que hay un traslado a medias (para ofrecer retomarlo al abrir la app).</summary>
    static void SavePending(string? dest)
    {
        var cfg = AppConfig.Load();
        cfg.PendingMove = dest;
        try { cfg.Save(); } catch { }
    }

    /// <summary>Pausado o detenido: lo ya copiado se conserva.</summary>
    void ShowStopped(string title, string? problem, bool isError)
    {
        var j = journal;
        string done = j == null ? "" : $"{j.VerifiedCount:N0} de {j.Files.Count:N0} archivos ya están copiados y verificados en el destino. ";
        ShowResult(isError ? "" : "", isError ? "Danger" : "Accent", title,
            (problem != null ? problem + "\n\n" : "") + done +
            "Puedes retomar ahora o más adelante (la app te lo ofrecerá al abrirla), o deshacer y borrar lo copiado en el destino. " +
            "El origen no se ha tocado.", null);
        Buttons(("Deshacer", ButtonKind.Normal, UndoCopy),
                ("Retomar después", ButtonKind.Normal, () => Close()),
                ("Retomar ahora", ButtonKind.Primary, StartCopy));
    }

    void ShowErrors()
    {
        var j = journal!;
        var errs = j.Files.Where(f => f.State == MoveState.Error).ToList();
        ShowResult("", "Danger", $"{errs.Count:N0} {(errs.Count == 1 ? "archivo no se pudo" : "archivos no se pudieron")} copiar",
            $"Se copiaron y verificaron {j.VerifiedCount:N0} de {j.Files.Count:N0} archivos. " +
            "Mientras falte alguno, la app sigue usando la carpeta actual y no se borra nada del origen. " +
            "Cierra los programas que puedan estar usando esos archivos y reintenta.",
            string.Join("\n", errs.Take(200).Select(f => $"• {f.Path}: {f.Error}")) + (errs.Count > 200 ? $"\n… y {errs.Count - 200} más" : ""));
        Buttons(("Deshacer", ButtonKind.Normal, UndoCopy),
                ("Retomar después", ButtonKind.Normal, () => Close()),
                ("Reintentar", ButtonKind.Primary, StartCopy));
    }

    void UndoCopy()
    {
        if (journal == null) { SavePending(null); Close(); return; }
        if (AppDialog.Show(this, $"¿Borrar del destino lo que se copió?\n\n{journal.Dest}\n\nEl origen no se toca: la app sigue usando la carpeta actual.",
                "Deshacer", MessageBoxButton.YesNo, MessageBoxImage.Warning, "Borrar la copia", "Cancelar") != MessageBoxResult.Yes) return;
        RootMover.Undo(journal);
        SavePending(null);
        Close();
    }

    // ---------- 3) Usar el destino y borrar el origen ----------

    void AfterVerified(bool alreadySwitched)
    {
        var j = journal!;
        if (!alreadySwitched)
        {
            // Todo verificado: desde ahora la app usa el destino
            j.Phase = MoveJournal.PhaseVerified;
            try { j.Save(); } catch { }
            var cfg = AppConfig.Load();
            cfg.RootFolder = j.Dest;
            cfg.RootIsExact = true;
            cfg.PendingMove = j.Move ? j.Dest : null;
            try { cfg.Save(); } catch { }
            if (!j.Move) RootMover.Finish(j);
        }
        NewRoot = j.Dest;

        string totals = $"{j.VerifiedCount:N0} archivos · {RootMover.Fmt(j.VerifiedBytes)}, todos verificados con SHA-256 " +
                        $"(origen: {j.Files.Count:N0} archivos · {RootMover.Fmt(j.TotalBytes)}).";
        if (!j.Move)
        {
            ShowResult("", "Accent", "Copia terminada",
                totals + $"\n\nLa app ya usa la nueva carpeta:\n{j.Dest}\n\nEl origen se conservó tal cual.", null);
            Buttons(("Listo", ButtonKind.Primary, () => Close()));
            return;
        }
        ShowResult("", "Accent", "Todo copiado y verificado",
            totals + $"\n\nLa app ya usa la nueva carpeta:\n{j.Dest}\n\n" +
            $"Último paso: borrar los archivos del origen para liberar {RootMover.Fmt(j.VerifiedBytes)} en {Path.GetPathRoot(j.Source)}", null);
        Buttons(("Conservar el origen", ButtonKind.Normal, KeepSource),
                ("Borrar el origen…", ButtonKind.Danger, DeleteSource));
    }

    void KeepSource()
    {
        RootMover.Finish(journal!);
        SavePending(null);
        ShowResult("", "Accent", "Listo",
            $"La app usa la nueva carpeta. El origen se conservó; si más adelante quieres liberar ese espacio, puedes borrarlo desde el Explorador:\n{journal!.Source}", null);
        Buttons(("Cerrar", ButtonKind.Primary, () => Close()));
    }

    async void DeleteSource()
    {
        var j = journal!;
        if (AppDialog.Show(this,
                $"¿Borrar los {j.VerifiedCount:N0} archivos del origen?\n\n{j.Source}\n\n" +
                "Ya están copiados y verificados en el destino. Se borran de forma permanente (no van a la papelera). " +
                "Un archivo que haya cambiado después de copiarse no se borra.",
                "Borrar el origen", MessageBoxButton.YesNo, MessageBoxImage.Warning, "Borrar el origen", "Cancelar") != MessageBoxResult.Yes) return;

        ButtonsPanel.IsEnabled = false;
        working = true;
        ResultTitle.Text = "Borrando el origen…";
        var r = await Task.Run(() => RootMover.DeleteSource(j, null));
        working = false;
        ButtonsPanel.IsEnabled = true;

        if (r.SourceMissing)
        {
            ShowResult("", "Danger", "No se puede acceder al origen",
                $"No se encuentra {j.Source} (¿el disco está desconectado?). No se marcó nada como borrado. " +
                "Conéctalo y vuelve a abrir la app para terminar.", null);
            Buttons(("Cerrar", ButtonKind.Primary, () => Close()));
            return;
        }
        // Lo que no se pudo borrar queda en el origen (con su copia verificada en el destino); el traslado está hecho
        RootMover.Finish(j);
        SavePending(null);

        ShowResult("", "Accent", "Traslado terminado",
            $"Archivos movidos: {r.Deleted:N0}\nEspacio liberado en el origen: {RootMover.Fmt(r.FreedBytes)}\n" +
            $"Errores: {r.Errors.Count:N0}" + (r.Errors.Count > 0 ? " (esos archivos siguen en el origen; ya tienen su copia verificada en el destino)" : ""),
            r.Errors.Count > 0 ? string.Join("\n", r.Errors.Take(200)) : null);
        Buttons(("Listo", ButtonKind.Primary, () => Close()));
    }

    // ---------- Utilidades ----------

    void ShowResult(string glyph, string colorKey, string title, string text, string? errors)
    {
        SetupPanel.Visibility = Visibility.Collapsed;
        ProgressPanel.Visibility = Visibility.Collapsed;
        ResultPanel.Visibility = Visibility.Visible;
        var brush = (Brush)FindResource(colorKey);
        ResultGlyph.Text = glyph;
        ResultGlyph.Foreground = brush;
        var c = brush is SolidColorBrush s ? s.Color : Colors.Gray;
        ResultIcon.Background = new SolidColorBrush(Color.FromArgb(0x2E, c.R, c.G, c.B));
        ResultTitle.Text = title;
        ResultText.Text = text;
        ErrorsBox.Visibility = errors != null ? Visibility.Visible : Visibility.Collapsed;
        ErrorsText.Text = errors ?? "";
        ButtonsPanel.IsEnabled = true;
    }

    enum ButtonKind { Normal, Primary, Danger }

    void Buttons(params (string Text, ButtonKind Kind, Action Click)[] buttons)
    {
        ButtonsPanel.Children.Clear();
        ButtonsPanel.IsEnabled = true;
        foreach (var (text, kind, click) in buttons)
        {
            var b = new Button { Content = text, MinWidth = 90, Margin = new Thickness(6, 0, 0, 0) };
            b.Style = kind switch
            {
                ButtonKind.Primary => (Style)FindResource("PrimaryButton"),
                ButtonKind.Danger => (Style)Resources["DangerFill"],
                _ => (Style)FindResource("BaseButton"),
            };
            b.Click += (_, _) => click();
            ButtonsPanel.Children.Add(b);
        }
    }

    void CloseX_Click(object sender, RoutedEventArgs e)
    {
        if (working) CancelCopy(); // la X durante la copia = cancelar (pausa)
        else Close();
    }

    void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (!working) return;
        e.Cancel = true; // primero que termine de pausar
        CancelCopy();
    }

    void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }
}
