"""从版本化夹具生成任务私有标准流 Probe；不添加产品或改宿主环境。"""
import argparse
from pathlib import Path
from xml.sax.saxutils import escape

parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument('--repository', required=True)
parser.add_argument('--out', required=True)
args = parser.parse_args()
repository = Path(args.repository).resolve()
output = Path(args.out).resolve()
fixture = repository / 'xutils-dotnet/tests/XUtils.Cli.Tests/fixtures/StreamProbe'
component = repository / 'xutils-dotnet/shared/XUtils.Cli/XUtils.Cli.csproj'
assert component.is_file() and fixture.is_dir(), '需要含共享组件的真实工作树'
project = (fixture / 'StreamProbe.csproj.txt').read_text(encoding='utf-8-sig')
project = project.replace('COMPONENT_PROJECT', escape(str(component)))
output.mkdir(parents=True, exist_ok=False)
(output / 'StreamProbe.csproj').write_text(project, encoding='utf-8')
(output / 'Program.cs').write_text((fixture / 'Program.cs.txt').read_text(encoding='utf-8-sig'), encoding='utf-8')
print(output)
