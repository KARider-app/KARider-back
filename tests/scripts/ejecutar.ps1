# Ejecuta las pruebas de scripts/ con Pester 5 y deja la cobertura en el formato genérico de SonarQube.
# Uso:  pwsh ./tests/scripts/ejecutar.ps1        (resultado: tests/scripts/TestResults/cobertura-sonar.xml)
$ErrorActionPreference = 'Stop'
$raiz = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$salida = Join-Path $PSScriptRoot 'TestResults'
New-Item -ItemType Directory -Force $salida | Out-Null

Import-Module Pester -MinimumVersion 5.5.0
$ajustes = New-PesterConfiguration
$ajustes.Run.Path = $PSScriptRoot
$ajustes.Run.PassThru = $true
$ajustes.Output.Verbosity = 'Detailed'
$ajustes.CodeCoverage.Enabled = $true
$ajustes.CodeCoverage.Path = Join-Path $raiz 'scripts/*.ps1'
$ajustes.CodeCoverage.OutputPath = Join-Path $salida 'jacoco.xml'
$resultado = Invoke-Pester -Configuration $ajustes
if ($resultado.Result -ne 'Passed') { throw 'Fallaron las pruebas de los scripts.' }

# Una línea cuenta como cubierta solo si se ejecutaron todas sus instrucciones.
$cobertura = $resultado.CodeCoverage
$faltan = @($cobertura.CommandsMissed | ForEach-Object { "$($_.File):$($_.Line)" })
$xml = [System.Text.StringBuilder]::new()
[void]$xml.AppendLine('<coverage version="1">')
foreach ($archivo in @($cobertura.CommandsExecuted) + @($cobertura.CommandsMissed) | Group-Object File) {
    $ruta = [System.IO.Path]::GetRelativePath($raiz, $archivo.Name).Replace('\', '/')
    [void]$xml.AppendLine("  <file path=`"$ruta`">")
    foreach ($linea in $archivo.Group.Line | Sort-Object -Unique) {
        $cubierta = ("$($archivo.Name):$linea" -notin $faltan).ToString().ToLowerInvariant()
        [void]$xml.AppendLine("    <lineToCover lineNumber=`"$linea`" covered=`"$cubierta`"/>")
    }
    [void]$xml.AppendLine('  </file>')
}
[void]$xml.AppendLine('</coverage>')
Set-Content -Path (Join-Path $salida 'cobertura-sonar.xml') -Value $xml.ToString() -Encoding utf8NoBOM
