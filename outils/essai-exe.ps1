<#
  Essai de bout en bout du .exe publié, piloté par l'accessibilité comme par un lecteur d'écran.
  Lecture seule : aucune action de nettoyage, de déplacement ou de démarrage n'est lancée.
#>
param(
    [Parameter(Mandatory)] [string] $Exe,
    [Parameter(Mandatory)] [string] $Captures
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Drawing, System.Windows.Forms
$A = [System.Windows.Automation.AutomationElement]
$Tout = [System.Windows.Automation.TreeScope]::Descendants
New-Item -ItemType Directory -Force $Captures | Out-Null

function Attendre([string] $quoi, [int] $secondes, [scriptblock] $condition) {
    $fin = (Get-Date).AddSeconds($secondes)
    while ((Get-Date) -lt $fin) {
        if ($script:app.HasExited) { throw "L'application s'est arrêtée (code $($script:app.ExitCode)) en attendant : $quoi" }
        $r = & $condition
        if ($r) { return $r }
        Start-Sleep -Milliseconds 400
    }
    Photo 'echec'
    throw "Délai dépassé : $quoi. Textes visibles : $((Textes) -join ' | ')"
}

function Trouver([string] $nom, $type) {
    $c = [System.Windows.Automation.AndCondition]::new(
        [System.Windows.Automation.PropertyCondition]::new($A::NameProperty, $nom),
        [System.Windows.Automation.PropertyCondition]::new($A::ControlTypeProperty, $type))
    $script:fenetre.FindFirst($Tout, $c)
}

function Textes {
    $c = [System.Windows.Automation.PropertyCondition]::new($A::ControlTypeProperty, [System.Windows.Automation.ControlType]::Text)
    $script:fenetre.FindAll($Tout, $c) | ForEach-Object { $_.Current.Name } | Where-Object { $_ }
}

function Cliquer([string] $nom, [int] $secondes = 15) {
    $b = Attendre "bouton « $nom »" $secondes {
        $x = Trouver $nom ([System.Windows.Automation.ControlType]::Button)
        if ($x -and $x.Current.IsEnabled) { $x }
    }
    $b.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
}

function Ouvrir([string] $ecran) {
    $e = Attendre "écran « $ecran »" 15 {
        $x = Trouver $ecran ([System.Windows.Automation.ControlType]::ListItem)
        if ($x) { $x } else { Trouver $ecran ([System.Windows.Automation.ControlType]::Button) }
    }
    $motif = $null
    if ($e.TryGetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern, [ref] $motif)) { $motif.Select() }
    else { $e.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke() }
    Start-Sleep -Seconds 1
}

function Photo([string] $nom) {
    try {
        $r = $script:fenetre.Current.BoundingRectangle
        $image = [System.Drawing.Bitmap]::new([int]$r.Width, [int]$r.Height)
        $dessin = [System.Drawing.Graphics]::FromImage($image)
        $dessin.CopyFromScreen([int]$r.X, [int]$r.Y, 0, 0, $image.Size)
        $image.Save((Join-Path $Captures "reel-$nom.png"))
        $dessin.Dispose(); $image.Dispose()
    } catch { Write-Host "Capture « $nom » impossible : $_" }
}

$script:app = Start-Process $Exe -PassThru
try {
    $script:fenetre = Attendre 'fenêtre principale' 60 {
        $script:app.Refresh()
        if ($script:app.MainWindowHandle -ne 0) { $A::FromHandle($script:app.MainWindowHandle) }
    }
    if ($script:fenetre.Current.Name -notlike 'PC Optimizer*') { throw "Titre inattendu : $($script:fenetre.Current.Name)" }

    $debut = Get-Date
    Cliquer 'Analyser mon PC' 30
    Attendre 'fin du diagnostic' 180 { Trouver 'Analyser à nouveau' ([System.Windows.Automation.ControlType]::Button) } | Out-Null
    Write-Host ("Diagnostic réel : {0:N0} s" -f ((Get-Date) - $debut).TotalSeconds)
    Photo '01-accueil'

    Ouvrir 'Diagnostic'
    Photo '02-diagnostic'
    # Le vrai processus administrateur : relance du .exe, tube, contrôle des deux côtés, lecture SMART.
    Cliquer 'Lire plus de détails'
    $r = Attendre 'réponse du processus administrateur' 120 { Textes | Where-Object { $_ -match 'mesures détaillées (a|n|ont)|accord administrateur n' } | Select-Object -First 1 }
    Write-Host "Processus administrateur : $r"
    if ($r -notmatch 'ajoutée') {
        Write-Host "Variables du compte : $((Get-Item 'HKCU:\Environment').Property -join ', ')"
        Photo 'echec'
        throw "Le processus administrateur n'a pas répondu correctement : $r"
    }

    Ouvrir 'Espace disque'
    $debut = Get-Date
    Cliquer 'Analyser C:'
    Attendre 'fin de l''analyse de C:' 900 { Trouver 'Analyser à nouveau' ([System.Windows.Automation.ControlType]::Button) } | Out-Null
    Write-Host ("Analyse réelle de C: : {0:N0} s" -f ((Get-Date) - $debut).TotalSeconds)
    Photo '03-espace'

    foreach ($ecran in 'Nettoyage', 'Déplacement', 'Démarrage', 'Historique', 'Paramètres') {
        Ouvrir $ecran
        Start-Sleep -Seconds 3
        Photo "10-$($ecran.ToLowerInvariant())"
        Write-Host "Écran « $ecran » affiché."
    }

    $reseau = @(Get-NetTCPConnection -OwningProcess $script:app.Id -ErrorAction SilentlyContinue)
    if ($reseau.Count) { throw "Connexion réseau inattendue : $($reseau | Out-String)" }
    Write-Host 'Aucune connexion réseau.'
}
finally {
    $journaux = Join-Path $env:LOCALAPPDATA 'PCOptimizer\journaux'
    if (Test-Path $journaux) { Get-ChildItem $journaux -File | ForEach-Object { Write-Host "--- $($_.Name)"; Get-Content $_.FullName -Tail 60 } }
    if (-not $script:app.HasExited) { Stop-Process -Id $script:app.Id -Force }
}
