# Pruebas de scripts/generar-secretos.ps1 (T-14). "dotnet" siempre es un doble: no se guarda ningún secreto real.
BeforeAll {
    $script:Guion = Join-Path $PSScriptRoot '../../scripts/generar-secretos.ps1'
    function dotnet { throw 'Las pruebas no deben ejecutar dotnet de verdad.' }
}

Describe 'generar-secretos.ps1' {
    BeforeEach {
        Mock dotnet { }
    }

    It 'muestra dos secretos distintos de 48 bytes y no guarda nada' {
        $lineas = & $script:Guion 6>&1 | ForEach-Object { "$_" }

        $jwt = ($lineas -like 'Jwt__SigningKey=*')[0] -replace '^Jwt__SigningKey=', ''
        $pepper = ($lineas -like 'Hashing__Pepper=*')[0] -replace '^Hashing__Pepper=', ''
        [Convert]::FromBase64String($jwt).Length | Should -Be 48
        [Convert]::FromBase64String($pepper).Length | Should -Be 48
        $jwt | Should -Not -Be $pepper
        Should -Invoke dotnet -Times 0 -Exactly
    }

    It 'con -UserSecrets los guarda en KARider.API sin mostrarlos en pantalla' {
        $lineas = & $script:Guion -UserSecrets 6>&1 | ForEach-Object { "$_" }

        foreach ($clave in 'Jwt:SigningKey', 'Hashing:Pepper') {
            Should -Invoke dotnet -Times 1 -Exactly -ParameterFilter {
                $args[0] -eq 'user-secrets' -and $args[1] -eq 'set' -and $args[2] -eq $clave -and
                [Convert]::FromBase64String($args[3]).Length -eq 48 -and $args[5] -like '*KARider.API'
            }
        }
        $lineas | Should -Be @('Secretos guardados en user-secrets de KARider.API.')
    }
}
