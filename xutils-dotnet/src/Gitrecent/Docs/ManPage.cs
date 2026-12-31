namespace Gitrecent;

internal static class ManPage
{
    internal static string Text => ($".mso zh.tmac\n.TH GITRECENT 1 \"2026-12-20\" \"gitrecent {JsonOut.ToolVersion}\" \"xutils\"\n" + Body + "\n.SH EXIT STATUS\n.nf\n" + HelpText.ExitCodeTable + "\n.fi\n").ReplaceLineEndings("\n");
    private const string Body = """
        .SH NAME
        gitrecent \- 查看近期提交、作者和文件变更
        .SH SYNOPSIS
        .B gitrecent
        [options] [repo] [\-\-] [pathspec...]
        .br
        .B gitrecent \-\-completion
        bash|zsh|pwsh
        .br
        .B gitrecent \-\-man
        .SH DESCRIPTION
        \-h 给出常用示例和暂存内容风险，\-\-help 列出完整选项和退出码。
        .br
        只读查询一个Git工作树；省略repo时使用当前目录。也接受工作树子目录。
        .br
        单独一个位置参数是repo；当前仓库按文件筛选须写gitrecent \-\- README.md。
        .br
        repo之后的位置参数和物理 \-\- 后的参数按原序拼接，原样交给Git作pathspec。
        路径相对工作树根目录；不自写Git路径通配语法。\-\- 后不再识别选项。
        .br
        减号开头的仓库目录请用 ./\-repo；\-\- 后的路径只作筛选，不作repo。
        .br
        不读取标准输入，不提供批处理。不抓取网络、不编辑历史，也不验证提交签名。
        .br
        摘要和诊断转义标题、作者和路径中的控制字符与反斜杠。用 \-\-json 读取原字段。
        历史排行 \-q 在终端转义路径，重定向时保留原路径。路径清单也可能含控制字符，传递文件名请用 \-\-files\-only \-0。
        .br
        repo名为gitrecent或gitrecent.exe时仍作目录，不当成程序名。
        .br
        @文件沿用官方逐行分词、引号、BOM及整行#注释；嵌套路径相对当前目录。
        循环、缺失或非普通响应文件返回用法错误；合法文件链接可读。
        物理 \-\- 后的@路径保持字面值，不展开响应文件。
        .SH OPTIONS
        .TP
        .B \-\-limit N
        默认最近10条；显式N为1至1000。范围查询未显式指定时不套用默认10。
        .TP
        .B \-\-days N / \-\-since time
        days为最近1至36500天；与since互斥。since原样交给Git解释，例如"2 weeks ago"。
        .TP
        .B \-\-author pattern
        使用Git作者匹配语义；不把me替换为当前用户。含空格的模式须加引号。
        .TP
        .B \-\-first\-parent
        只沿第一父提交查看合并历史。
        .TP
        .B \-\-group directory
        按文件的顶层目录聚合；顶层文件归入_，与同名目录允许碰撞。
        .TP
        .B \-\-extensions csv
        在已选出的提交中筛选文件扩展名；逗号分隔，可带一个前导点，忽略大小写并去重。
        .br
        拒绝空项、多点、路径分隔符和通配字符。不为凑满limit补查提交。
        去掉没有匹配文件的提交，再聚合作者、文件、目录和每天计数。
        .TP
        .B \-\-heatmap
        按已选提交的作者日期原偏移日历日计数；每条提交计一次，不补空日期。
        .TP
        .B \-\-range A..B
        默认查看B可达而A不可达的提交，不要求A为B的祖先。净变化模式直接比较两棵树。
        .br
        只接受两端非空的两点范围，不接受三点范围。端点由Git解析为提交后再查询。
        .br
        历史查询未写limit时取完整范围，最多100000个候选提交；显式limit多取一条判定truncated。
        先按limit截取，再按扩展名筛选；truncated表示候选截断，不表示筛选后是否凑满。
        .TP
        .B \-\-files\-only
        按文件排行只列历史触及路径，每条以LF结束。先按触及次数降序，再按原路径序号升序去重。
        相对调用时的当前目录，跨盘用绝对路径。保留已删除路径，改名按Git实际列名。
        .br
        默认不计算净差异。不能与JSON、quiet、verbose、group、heatmap合用。
        .TP
        .B \-\-net
        需与 \-\-range A..B 合用。直接比较两端提交的树，按路径升序列出变更，排除已还原的变化。
        默认按删除和新增处理改名。可用JSON读取changes，或用文件清单取路径。只在清单支持当前普通文件过滤。
        不接受提交数量、作者、时间、第一父提交、分组和热力图。每次比较两流合计最多64MiB。
        .TP
        .B \-\-staged / \-\-unstaged / \-\-untracked
        依次查询已暂存变化（HEAD到索引）、未暂存的已跟踪变化（索引到工作树）或未跟踪且未忽略的文件。
        一次只选一种，不与净变化、修订范围、提交筛选、分组或热力图合用。首次提交前也能列出暂存新增。
        .br
        支持路径、扩展名和文件清单。按路径升序列出，未跟踪状态为问号，不接受改名识别和状态筛选。
        已跟踪查询遇到范围内未解决的冲突退出1。每次查询两流合计最多64MiB。
        清单下游读取的是工作树当前字节，可能与暂存内容不同。
        .TP
        .BI \-\-staged\-content " 路径"
        将索引中一个普通文件的原始字节写到管道或文件，不转码，不加换行。直接输出到终端退出2。
        路径相对仓库根，区分大小写，通配符按字面处理。与选项同名时写成 \-\-staged\-content=文件名。
        只有退出 0 时才可将零字节视为空文件。添加意向返回 4，无法确认索引记录格式返回 1。
        仅能配合 \-\-repo 目录、\-\-no\-color 使用。
        .br
        首次提交前也可用，无需工作树文件。空文件成功，路径缺失、只有添加意向或本地对象不存在返回4。
        未解决的冲突返回1，非法路径、链接、子模块、目录和超过64MiB的内容返回3。
        每次Git查询限30秒。使用本地原始对象号，不使用替换引用、过滤器或网络。
        .TP
        .B \-\-renames
        净变化和已跟踪差异按Git的50%相似度门槛识别改名。路径筛选先由Git处理，可能只匹配改名的一侧。
        未暂存查询不查未跟踪的新名。
        改名明细保留原名、新名和相似度，扩展名筛选和清单只看新名。
        .TP
        .BI \-\-status " AMDRT"
        按净变化或已跟踪差异的状态筛选。组合不重复的大写字母，对应新增、修改、删除、改名和类型变化。
        R需显式开启改名识别。非法值退出3，选项组合冲突退出2。
        .TP
        .B \-0, \-\-zero
        需与文件清单同用。每条以NUL结束，保留路径中的换行；行模式含换行返回3。
        .TP
        .B \-\-existing
        需与文件清单同用。只列当前普通文件，跳过缺失、目录、特殊文件和仓内链接。
        仅查元数据，权限不足返回5。包括同名重建的未跟踪文件，不能保证后续仍可读。
        .TP
        .B \-\-json
        输出JSON报告；摘要来自默认输出的同一数据。version与程序版本一致。
        .br
        成功含tool、 version、 command、 ok、 result、 error。历史摘要的result包含repo、 branch、 head、
        limit、 days、 since、 author、 first_parent、 paths、 提交/作者/文件计数及对应列表。
        .br
        group/groups未启用为null；extensions、heatmap、range未启用时省略。
        范围不限条数时limit为null；range包含expression、from_sha、to_sha和truncated。
        .br
        净变化的result包含repo、range、renames、status、paths、extensions、change_count、changes。
        range只含表达式和两个提交号。每条记录含status、path、old_path、similarity，后两项仅改名时非空。
        提交前查询用source替代range，值为staged、unstaged或untracked。
        .br
        失败时ok为false、result为null、error含code和message；无匹配提交仍成功。
        .TP
        .B \-q, \-\-quiet
        历史查询只列文件触及次数和路径，以制表符分隔。净变化和提交前查询只列状态和路径。
        .TP
        .B \-v, \-\-verbose
        历史查询显示完整提交编号、时间、作者邮箱和每条提交触及的文件。
        .br
        净变化另列两个端点编号。提交前查询另列仓库根。
        .TP
        .B \-\-no\-color
        禁用颜色；同时尊重NO_COLOR与非终端输出。
        .TP
        .B \-\-completion bash|zsh|pwsh / \-\-man
        单独生成补全脚本或完整手册，不启动Git。不能与repo、pathspec或查询选项同用。
        补全只枚举本地目录/文件与固定选项，不执行候选、不写profile。
        首个位置补全仓库目录，之后从就近.git标记所在目录补全pathspec，不补全修订名。
        .TP
        .B \-h, \-\-help / \-V, \-\-version
        查看用法或版本。
        .SH PROCESS AND ENCODING
        每个Git子进程的30秒预算覆盖进程退出及stdout、stderr全部读完，二者并发排空。
        范围查询两流合计最多64MiB；超过提交数或字节预算返回range_too_large/3，不输出半截摘要。
        .br
        日志增量解析。单行最多67108864个UTF16码元，其他命令元数据最多65536个码元。
        超长返回1。诊断超出65536个码元只留前缀，其余继续验证。
        .br
        Git没有交互输入，stdin立即关闭；禁凭据提示和可选索引锁。
        摘要明确禁用签名展示、外部diff和textconv，不执行配置的签名程序。
        不全面禁止用户Git配置；继承Git环境仍按Git本身解释。
        .br
        Git输出严格按UTF8解码，非法字节返回git_failed/1；合法U+FFFD本身仍允许。
        非UTF8文件名不以替代字符伪装成成功。Git诊断使用C语言环境。
        .br
        Windows真实控制台使用Unicode输出，重定向和Unix输出无BOM UTF8；独立判断两条输出通道。
        不改变宿主代码页和控制台模式。标准流读写失败返回1，错误通道也不可写时不泄露异常栈。
        .br
        超时和CtrlC只清理当前启动的Git进程树，不按名称扫描用户进程；CtrlC保持系统信号退出类别。
        已先退出而留有后台后代时不扫描或重建进程归属；关闭持有管道使写入方收到断管。
        .SH EXAMPLES
        .nf
        gitrecent
        gitrecent \-\-days 7 \-\-json
        gitrecent \-\-since "2 weeks ago" \-\-json
        gitrecent \-\-first\-parent
        gitrecent \-\- README.md
        gitrecent \-\-group directory \-\-limit 5
        gitrecent \-\-extensions cs,md
        gitrecent \-\-heatmap \-\-json
        gitrecent \-\-files\-only
        gitrecent \-\-files\-only \-0
        gitrecent \-\-files\-only \-\-existing \-0
        gitrecent \-\-staged
        gitrecent \-\-staged\-content README.md > staged.bin
        gitrecent \-\-unstaged \-\-json
        gitrecent \-\-untracked \-\-files\-only \-\-existing \-0
        gitrecent \-\-range base..topic \-\-json
        gitrecent \-\-files\-only \-\-net \-\-range base..topic
        gitrecent \-\-net \-\-range base..topic \-\-renames \-\-status AMR \-\-json
        gitrecent \-\-net \-\-range base..topic \-\-renames \-\-status R \-\-files\-only \-0
        gitrecent \-\-completion bash > gitrecent-completion.bash
        gitrecent \-\-man > gitrecent.1
        .fi
        """;
}
