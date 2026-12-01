# 唯一工具登记：条目顺序固定定位与报告顺序；CaseOrder 保留历史执行顺序。
# DotnetRequired 保留旧入口仅前八个 .NET 工具缺产物时退出 2 的边界。
@(
    [pscustomobject]@{ Name = 'pathx'; Stack = 'dotnet'; Project = 'Pathx'; CaseOrder = 1; DotnetRequired = $true; Label = 'pathx ' }
    [pscustomobject]@{ Name = 'whichx'; Stack = 'dotnet'; Project = 'Whichx'; CaseOrder = 2; DotnetRequired = $true; Label = 'whichx' }
    [pscustomobject]@{ Name = 'timex'; Stack = 'dotnet'; Project = 'Timex'; CaseOrder = 4; DotnetRequired = $true; Label = 'timex ' }
    [pscustomobject]@{ Name = 'jsoncheck'; Stack = 'dotnet'; Project = 'Jsoncheck'; CaseOrder = 5; DotnetRequired = $true; Label = 'jsoncheck' }
    [pscustomobject]@{ Name = 'gitrecent'; Stack = 'dotnet'; Project = 'Gitrecent'; CaseOrder = 6; DotnetRequired = $true; Label = 'gitrecent' }
    [pscustomobject]@{ Name = 'linex'; Stack = 'dotnet'; Project = 'Linex'; CaseOrder = 7; DotnetRequired = $true; Label = 'linex' }
    [pscustomobject]@{ Name = 'diffline'; Stack = 'dotnet'; Project = 'Diffline'; CaseOrder = 8; DotnetRequired = $true; Label = 'diffline' }
    [pscustomobject]@{ Name = 'newerx'; Stack = 'dotnet'; Project = 'Newerx'; CaseOrder = 9; DotnetRequired = $true; Label = 'newerx' }
    [pscustomobject]@{ Name = 'envx'; Stack = 'dotnet'; Project = 'Envx'; CaseOrder = 10; DotnetRequired = $false; Label = 'envx' }
    [pscustomobject]@{ Name = 'kvx'; Stack = 'dotnet'; Project = 'Kvx'; CaseOrder = 11; DotnetRequired = $false; Label = 'kvx' }
    [pscustomobject]@{ Name = 'gitwhy'; Stack = 'dotnet'; Project = 'Gitwhy'; CaseOrder = 12; DotnetRequired = $false; Label = 'gitwhy' }
    [pscustomobject]@{ Name = 'runx'; Stack = 'dotnet'; Project = 'Runx'; CaseOrder = 13; DotnetRequired = $false; Label = 'runx' }
    [pscustomobject]@{ Name = 'sizex'; Stack = 'go'; Project = ''; CaseOrder = 3; DotnetRequired = $false; Label = 'sizex ' }
    [pscustomobject]@{ Name = 'retryx'; Stack = 'go'; Project = ''; CaseOrder = 14; DotnetRequired = $false; Label = 'retryx' }
    [pscustomobject]@{ Name = 'waitx'; Stack = 'go'; Project = ''; CaseOrder = 15; DotnetRequired = $false; Label = 'waitx ' }
    [pscustomobject]@{ Name = 'portcheck'; Stack = 'go'; Project = ''; CaseOrder = 16; DotnetRequired = $false; Label = 'portcheck' }
    [pscustomobject]@{ Name = 'dnsx'; Stack = 'go'; Project = ''; CaseOrder = 17; DotnetRequired = $false; Label = 'dnsx ' }
    [pscustomobject]@{ Name = 'emptyx'; Stack = 'go'; Project = ''; CaseOrder = 18; DotnetRequired = $false; Label = 'emptyx' }
    [pscustomobject]@{ Name = 'exitx'; Stack = 'go'; Project = ''; CaseOrder = 19; DotnetRequired = $false; Label = 'exitx ' }
    [pscustomobject]@{ Name = 'recentx'; Stack = 'go'; Project = ''; CaseOrder = 20; DotnetRequired = $false; Label = 'recentx' }
    [pscustomobject]@{ Name = 'urlx'; Stack = 'go'; Project = ''; CaseOrder = 21; DotnetRequired = $false; Label = 'urlx  ' }
    [pscustomobject]@{ Name = 'logx'; Stack = 'go'; Project = ''; CaseOrder = 22; DotnetRequired = $false; Label = 'logx  ' }
    [pscustomobject]@{ Name = 'driftx'; Stack = 'go'; Project = ''; CaseOrder = 23; DotnetRequired = $false; Label = 'driftx' }
    [pscustomobject]@{ Name = 'hashx'; Stack = 'cpp'; Project = ''; CaseOrder = 24; DotnetRequired = $false; Label = 'hashx ' }
    [pscustomobject]@{ Name = 'headx'; Stack = 'cpp'; Project = ''; CaseOrder = 25; DotnetRequired = $false; Label = 'headx ' }
    [pscustomobject]@{ Name = 'encx'; Stack = 'cpp'; Project = ''; CaseOrder = 26; DotnetRequired = $false; Label = 'encx  ' }
    [pscustomobject]@{ Name = 'proctree'; Stack = 'cpp'; Project = ''; CaseOrder = 27; DotnetRequired = $false; Label = 'proctree' }
    [pscustomobject]@{ Name = 'watchfile'; Stack = 'cpp'; Project = ''; CaseOrder = 28; DotnetRequired = $false; Label = 'watchfile' }
    [pscustomobject]@{ Name = 'pidofx'; Stack = 'cpp'; Project = ''; CaseOrder = 29; DotnetRequired = $false; Label = 'pidofx' }
    [pscustomobject]@{ Name = 'ownx'; Stack = 'cpp'; Project = ''; CaseOrder = 30; DotnetRequired = $false; Label = 'ownx' }
)
