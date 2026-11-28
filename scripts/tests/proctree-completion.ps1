param([Parameter(Mandatory)][string]$Completion)
$ErrorActionPreference = 'Stop'
. $Completion

$cases = @(
    @{Line='proctree --complet'; Want='--completion'},
    @{Line='proctree.exe --complet'; Want='--completion'},
    @{Line='proctree --completion b'; Want='bash'},
    @{Line='proctree --completion=z'; Want='--completion=zsh'},
    @{Line='proctree --format d'; Want='dot'},
    @{Line='proctree --format=d'; Want='--format=dot'},
    @{Line='proctree --show path,m'; Completed='proctree --show path,memory'},
    @{Line='proctree --show=path,m'; Completed='proctree --show=path,memory'},
    @{Line='proctree --interval 5'; Want='5s'},
    @{Line='proctree --timeout 1m'; Want='1m'},
    @{Line='proctree --depth 0'; Want='0'},
    @{Line='proctree --name proctree --anc'; Want='--ancestors'}
)
foreach ($case in $cases) {
    $result = [System.Management.Automation.CommandCompletion]::CompleteInput($case.Line,$case.Line.Length,$null)
    $values = @($result.CompletionMatches | ForEach-Object CompletionText)
    if ($case.Completed) {
        $completed = @($values | ForEach-Object {
            $case.Line.Substring(0,$result.ReplacementIndex) + $_ +
                $case.Line.Substring($result.ReplacementIndex + $result.ReplacementLength)
        })
        if ($case.Completed -notin $completed) { throw "替换结果错误：$($case.Line) -> $($completed -join ',')" }
    } elseif ($case.Want -notin $values) { throw "补全缺失：$($case.Line) -> $($values -join ',')" }
}
foreach ($line in @('proctree -- --complet','proctree --man --complet',
                    'proctree --completion bash --complet','proctree --name --complet',
                    'proctree --pid --complet')) {
    $result = [System.Management.Automation.CommandCompletion]::CompleteInput($line,$line.Length,$null)
    if ('--completion' -in @($result.CompletionMatches | ForEach-Object CompletionText)) {
        throw "不应在当前参数位置提供选项：$line"
    }
}
Write-Output 'PowerShell 实际补全消费：17 项通过'
