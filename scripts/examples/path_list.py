"""小型路径清单的跨系统交接示例，使用方法见 docs/development/path-pipes.md。"""

import subprocess


def check_records(data):
    """检查原始字节，不修剪、解码后重写或补齐路径。"""
    if not isinstance(data, bytes):
        raise ValueError("需要以二进制方式捕获清单")
    if data and (not data.endswith(b"\0") or data.startswith(b"\0") or b"\0\0" in data):
        raise ValueError("路径清单有空项或缺少末尾 NUL")
    data.decode("utf-8")
    return data.count(b"\0")


def consume_paths(source, pathx, target, consumer):
    """上游成功且零目标时返回 None，否则返回消费者成功写出的原始字节。"""
    source.check_returncode()
    count = check_records(source.stdout)
    if not count:
        return None

    # 转换可能补全末项或在报错时留下部分输出，必须分两次检查。
    converted = subprocess.run(
        [pathx, "convert", "--to", target, "--read0", "-0", "-"],
        input=source.stdout, stdout=subprocess.PIPE, check=True, timeout=30,
    ).stdout
    if check_records(converted) != count:
        raise ValueError("转换前后路径条数不一致")
    return subprocess.run(
        consumer, input=converted, stdout=subprocess.PIPE, check=True, timeout=30,
    ).stdout
