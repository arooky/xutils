"""检查新版输出能否通过旧版 JSON Schema。仅使用本地 Draft 2020-12 契约。"""
import argparse
from copy import deepcopy
from decimal import Decimal
from itertools import islice
import json
import math
from pathlib import Path
import re
import sys
from urllib.parse import unquote

from jsonschema import Draft202012Validator as Validator, SchemaError
from referencing import Registry


DRAFT = "https://json-schema.org/draft/2020-12/schema"
ANNOTATIONS = {"title", "description", "$comment", "examples", "default", "deprecated", "readOnly",
               "writeOnly", "$schema", "$id", "$defs"}
MAPS = {"properties", "patternProperties", "dependentSchemas", "$defs"}
LISTS = {"allOf", "anyOf", "oneOf", "prefixItems"}
SINGLE = {"items", "additionalProperties", "not", "if", "then", "else", "contains",
          "propertyNames", "unevaluatedItems", "unevaluatedProperties", "contentSchema"}
SIMPLE = {"type", "enum", "const", "required", "properties", "additionalProperties", "items",
          "uniqueItems", "minItems", "maxItems", "minimum", "maximum", "exclusiveMinimum",
          "exclusiveMaximum", "minLength", "maxLength", "minProperties", "maxProperties",
          "if", "then", "else", "anyOf", "allOf"}
KINDS = {"integer", "number", "boolean", "object", "array", "string", "null"}
VERSION = re.compile(r"(?:0|[1-9][0-9]*)(?:\.(?:0|[1-9][0-9]*)){2}")
LIMIT = 4096


class Review(Exception):
    """证据不足。"""


def pointer(parts):
    return "#" + "".join("/" + str(p).replace("~", "~0").replace("/", "~1") for p in parts)


def distinct(pairs):
    result = {}
    for key, value in pairs:
        if key in result:
            raise ValueError("JSON 成员名重复")
        result[key] = value
    return result


def finite(text):
    value = float(text)
    if not math.isfinite(value):
        raise ValueError("数值超出可表示范围")
    if Decimal(str(value)) != Decimal(text):
        raise Review("小数精度超出当前验证器可无损读取的范围")
    return value


def read(path):
    if str(path).startswith(("//", "\\\\")):
        raise ValueError("只读取本地普通文件")
    if not path.is_file():
        if not path.exists():
            raise FileNotFoundError()
        raise ValueError("只接受普通文件")
    try:
        return json.loads(path.read_text(encoding="utf-8-sig"), object_pairs_hook=distinct,
                          parse_float=finite, parse_constant=finite)
    except (UnicodeError, json.JSONDecodeError) as error:
        raise ValueError("输入不是有效的 UTF-8 JSON") from error


def check_schema(doc):
    if isinstance(doc, dict) and doc.get("$schema", DRAFT) != DRAFT:
        raise ValueError("仅支持 Draft 2020-12")
    try:
        Validator.check_schema(doc)
    except SchemaError as error:
        raise ValueError("无效 Schema，位置 " + pointer(error.absolute_path)) from error


def target(ref):
    if not ref.startswith("#"):
        raise ValueError("禁止外部引用")
    if re.search(r"%(?![0-9a-fA-F]{2})", ref):
        raise ValueError("引用转义错误")
    text = unquote(ref[1:], errors="strict")
    if not text:
        return ()
    if not text.startswith("/"):
        raise Review("仅分析 JSON Pointer，锚点需复核")
    if re.search(r"~(?![01])", text):
        raise ValueError("引用中的 JSON Pointer 转义错误")
    return tuple(s.replace("~1", "/").replace("~0", "~") for s in text[1:].split("/"))


class Document:
    def __init__(self, doc):
        check_schema(doc)
        self.doc = doc
        self.refs = set()
        self.nodes = {}
        self.blockers = []
        self.index(doc, ())
        rules = [node for node in self.nodes.values() if isinstance(node, dict)]
        scoped = any("unevaluatedProperties" in node or "unevaluatedItems" in node for node in rules)
        # 把带相邻断言的 $ref 展开成 allOf 会改变“哪些属性已求值”的可见范围。
        self.unevaluated = scoped
        self.scoped = scoped and any("$ref" in node and set(node) - ANNOTATIONS - {"$ref"} for node in rules)
        for path in self.refs:
            if path not in self.nodes:
                raise ValueError("引用未指向有效的本地子 Schema：" + pointer(path))
        # 注册表没有检索函数，即使第三方验证器遇到未知资源也不能联网。
        self.validator = Validator(doc, registry=Registry())

    def index(self, node, pos):
        self.nodes[pos] = node
        if isinstance(node, bool):
            return
        if pos and ("$id" in node or "$schema" in node):
            self.blockers.append("嵌套资源或方言需要复核")
        if "$vocabulary" in node or "$dynamicRef" in node or "$recursiveRef" in node:
            self.blockers.append("动态引用或自定义词汇需要复核")
        for name in ("$ref", "$dynamicRef", "$recursiveRef"):
            if name in node:
                if not isinstance(node[name], str):
                    raise ValueError("引用必须为字符串")
                try:
                    self.refs.add(target(node[name]))
                except Review as error:
                    self.blockers.append(str(error))
        for key, value in node.items():
            if key in MAPS:
                for name, child in value.items():
                    self.index(child, (*pos, key, name))
            if key in LISTS:
                for i, child in enumerate(value):
                    self.index(child, (*pos, key, str(i)))
            if key in SINGLE:
                self.index(value, (*pos, key))

    def sample_errors(self, value):
        # 验证前沿有限样例保守检查所有可能分支。仅沿实际子实例下降的引用允许再次到达同一规则。
        # 不缓存共享分支的工作量，菱形引用的每条路径均计入预算。具体判定交给原版验证器。
        if self.blockers:
            raise Review(self.blockers[0])
        active = set()
        budget = 50000

        def visit(node, item):
            nonlocal budget
            budget -= 1
            if budget < 0 or len(active) > 100:
                raise Review("样例引用超过工作量或深度上限")
            if isinstance(node, bool):
                return
            key = id(node), id(item)
            if key in active:
                raise Review("引用在同一实例上循环，未校验该样例")
            # 未求值属性和元素可能使库重新访问已检查的分支，不估算这类递归工作量。
            if self.unevaluated and any(node_id == id(node) for node_id, _ in active):
                raise Review("递归引用与未求值约束同时出现，未校验该样例")
            active.add(key)
            if "$ref" in node:
                visit(self.nodes[target(node["$ref"])], item)
            for name in ("not", "if", "then", "else"):
                if name in node:
                    visit(node[name], item)
            for name in ("allOf", "anyOf", "oneOf"):
                for rule in node.get(name, []):
                    visit(rule, item)
            if isinstance(item, dict):
                for name, rule in node.get("dependentSchemas", {}).items():
                    if name in item:
                        visit(rule, item)
                props = node.get("properties", {})
                for name, child in item.items():
                    if "propertyNames" in node:
                        visit(node["propertyNames"], name)
                    if name in props:
                        visit(props[name], child)
                    for pattern, rule in node.get("patternProperties", {}).items():
                        if re.search(pattern, name):
                            visit(rule, child)
                    if name not in props and "additionalProperties" in node:
                        visit(node["additionalProperties"], child)
                    if "unevaluatedProperties" in node:
                        visit(node["unevaluatedProperties"], child)
            if isinstance(item, list):
                prefix = node.get("prefixItems", [])
                for i, child in enumerate(item):
                    if i < len(prefix):
                        visit(prefix[i], child)
                    elif "items" in node:
                        visit(node["items"], child)
                    for name in ("contains", "unevaluatedItems"):
                        if name in node:
                            visit(node[name], child)
            active.remove(key)

        visit(self.doc, value)
        return self.validator.iter_errors(value)

    def expanded(self):
        if self.blockers:
            raise Review(self.blockers[0])
        cache = {}
        active = set()
        budget = 50000

        def expand(pos):
            nonlocal budget
            budget -= 1
            if budget < 0 or len(active) > 100:
                raise Review("引用展开超过工作量或深度上限")
            if pos in active:
                raise Review("存在循环引用，无法静态展开完整契约")
            if pos in cache:
                return cache[pos]
            node = self.nodes[pos]
            if isinstance(node, bool):
                cache[pos] = node
                return node
            active.add(pos)
            result = {}
            for key, value in node.items():
                if key in ANNOTATIONS or key == "$ref":
                    continue
                if key in MAPS:
                    result[key] = {k: expand((*pos, key, k)) for k in value}
                elif key in LISTS:
                    result[key] = [expand((*pos, key, str(i))) for i in range(len(value))]
                elif key in SINGLE:
                    result[key] = expand((*pos, key))
                else:
                    result[key] = value
            if "$ref" in node:
                ref = expand(target(node["$ref"]))
                result = {"allOf": [ref, result]} if result else ref
            active.remove(pos)
            cache[pos] = result
            return result

        for path in self.nodes:
            expand(path)
        # 共享指针也计入展开体积，限制菱形引用引起的重复验证。
        todo = [cache[()]]
        while todo:
            budget -= 1
            if budget < 0:
                raise Review("引用展开超过工作量上限")
            item = todo.pop()
            if isinstance(item, dict):
                todo.extend(item.values())
            elif isinstance(item, list):
                todo.extend(item)
        return cache[()]


def same(left, right):
    # Python 的 True == 1，不可直接用容器相等判断 JSON Schema。
    return json.dumps(left, sort_keys=True) == json.dumps(right, sort_keys=True)


def kinds(schema):
    t = schema.get("type", KINDS)
    names = {t} if isinstance(t, str) else set(t)
    if "number" in names:
        names.add("integer")
    return names


def choices(schema):
    if isinstance(schema, dict):
        if "const" in schema:
            return [schema["const"]]
        return schema.get("enum")
    return None


def prop(schema, name):
    return schema.get("properties", {}).get(name, {}) if isinstance(schema, dict) else {}


def pinned(doc, name):
    if not isinstance(doc, dict) or doc.get("type") != "object" or name not in doc.get("required", []):
        return None
    node = prop(doc, name)
    if isinstance(node, dict) and isinstance(node.get("const"), str):
        return node["const"]
    return None


def version_reader(old, new, policy, versions):
    before, after = versions["old"], versions["new"]
    if policy == "exact" or before == after or not before or not after:
        return old
    first_tool = pinned(old.doc, "tool")
    if not first_tool or first_tool != pinned(new.doc, "tool"):
        return old
    if not all(VERSION.fullmatch(x) for x in (before, after)):
        return old
    for schema in (old, new):
        if set(prop(schema.doc, "version")) - {"type", "const", "title", "description"}:
            return old
        if any(path[:2] == ("properties", "version") or path == ("properties",) for path in schema.refs):
            return old
    reader = deepcopy(old.doc)
    reader["properties"]["version"]["const"] = after
    versions["applied"] = True
    return Document(reader)

def finding(code, path, message):
    return {"code": code, "path": pointer(path), "message": message}


class Inclusion:
    """只用充分条件证明子集。返回的疑点须由完整文档校验或人工确认。"""
    def __init__(self):
        self.left = 12000

    def compare(self, old, new, path=()):
        self.left -= 1
        if self.left < 0:
            raise Review("组合分析超过工作量上限")
        if old is True or old == {} or new is False or same(old, new):
            return []
        if old is False:
            return [finding("forbidden", path, "旧契约禁止此值")]
        if new is True:
            new = {}
        if choices(new) is not None:
            check = Validator(old, registry=Registry())
            if all(check.is_valid(v) for v in choices(new)):
                return []
            return [finding("value", path, "新版常量或枚举有旧约束不接受的值")]
        if set(new) == {"anyOf"}:
            return [risk for i, branch in enumerate(new["anyOf"])
                    for risk in self.compare(old, branch, (*path, "anyOf", i))]
        if set(new) == {"allOf"} and any(not self.compare(old, branch, path) for branch in new["allOf"]):
            return []
        risks = []

        def warn(code, key, text):
            risks.append(finding(code, (*path, key), text))

        for key in sorted((old.keys() | new.keys()) - SIMPLE):
            if (key.startswith("unevaluated") or key in {"prefixItems", "patternProperties"}
                    or key not in old or key not in new or not same(old[key], new[key])):
                warn("constraint", key, "组合或约束变化需要复核")
        if not kinds(new) <= kinds(old):
            warn("type", "type", "新版可能输出旧类型集合以外的值")
        if choices(old) is not None:
            warn("enum", "const" if "const" in old else "enum", "旧版有限取值约束可能丢失")
        if "object" in kinds(new):
            for key in sorted(set(old.get("required", [])) - set(new.get("required", []))):
                risks.append(finding("required", (*path, "properties", key), "旧版必需属性在新版中可能缺失"))
            a, b = old.get("properties", {}), new.get("properties", {})
            extra_a, extra_b = old.get("additionalProperties", True), new.get("additionalProperties", True)
            for key in sorted(a.keys() | b.keys()):
                risks.extend(self.compare(a.get(key, extra_a), b.get(key, extra_b), (*path, "properties", key)))
            risks.extend(self.compare(extra_a, extra_b, (*path, "additionalProperties")))
        if "array" in kinds(new):
            risks.extend(self.compare(old.get("items", True), new.get("items", True), (*path, "items")))
            if old.get("uniqueItems") and not new.get("uniqueItems"):
                warn("unique", "uniqueItems", "新版允许重复元素")
        for key in ("minimum", "maximum", "exclusiveMinimum", "exclusiveMaximum",
                    "minItems", "maxItems", "minLength", "maxLength", "minProperties", "maxProperties"):
            if key not in old:
                continue
            lower = key.startswith(("min", "exclusiveMin"))
            if key not in new or (new[key] < old[key] if lower else new[key] > old[key]):
                warn("bound", key, "边界可能放宽")
        if "if" in old:
            if "if" not in new or not same(old["if"], new["if"]):
                warn("condition", "if", "条件判别发生变化")
            else:
                for key in ("then", "else"):
                    risks.extend(self.compare(old.get(key, True), new.get(key, True), (*path, key)))
        for i, required in enumerate(old.get("allOf", [])):
            if not any(not self.compare(required, part, path) for part in new.get("allOf", [])):
                risks.append(finding("all_of", (*path, "allOf", i), "未找到足以覆盖旧约束的新版分支"))
        if "anyOf" in old:
            for i, branch in enumerate(new.get("anyOf", [new])):
                if not any(not self.compare(option, branch, path) for option in old["anyOf"]):
                    risks.append(finding("any_of", (*path, "anyOf", i), "新版分支未被旧版任一分支覆盖"))
        return risks


def probes(schema, depth=0, remaining=None):
    """小规模构造候选，绝不把候选生成失败解释为安全。"""
    if remaining is None:
        remaining = [LIMIT * 2]
    remaining[0] -= 1
    if remaining[0] < 0:
        raise Review("合成探针超过工作量上限")
    if depth > 8 or schema is False:
        return
    if schema is True:
        schema = {}
    if choices(schema) is not None:
        yield from choices(schema)
        return
    for keyword in ("anyOf", "oneOf", "allOf"):
        for branch in schema.get(keyword, []):
            yield from islice(probes(branch, depth + 1, remaining), 24)
    types = kinds(schema)
    for kind, values in (("null", [None]), ("boolean", [False, True]), ("integer", [0, -1, 1, 2, 100]),
                         ("number", [0.5]), ("string", ["", "a", "0", "abc", "test", "新增"])):
        if kind in types:
            yield from values
    for keyword in ("minimum", "exclusiveMinimum", "maximum", "exclusiveMaximum"):
        if keyword in schema:
            x = schema[keyword]
            yield x
            yield x + (1 if keyword in ("minimum", "exclusiveMinimum") else -1)
    for keyword in ("minLength", "maxLength"):
        if keyword in schema and schema[keyword] <= 1024:
            yield "a" * schema[keyword]
    if "array" in types:
        yield []
        for item in islice(probes(schema.get("items", {}), depth + 1, remaining), 12):
            for n in {1, 2, schema.get("minItems", 0), schema.get("maxItems", 0)}:
                if 0 < n <= 24:
                    yield [item] * n
    if "object" in types:
        required = set(schema.get("required", []))
        props = schema.get("properties", {})
        base = {}
        for key in sorted(required):
            rule = props.get(key, schema.get("additionalProperties", {}))
            validator = Validator(rule, registry=Registry())
            base[key] = next((v for v in islice(probes(rule, depth + 1, remaining), 32) if validator.is_valid(v)), None)
        yield base
        for key, rule in props.items():
            for value in islice(probes(rule, depth + 1, remaining), 40):
                yield {**base, key: value}
        yield {**base, "__extra__": None}
        for key in ("then", "else"):
            if key in schema:
                for partial in islice(probes(schema[key], depth + 1, remaining), 20):
                    if isinstance(partial, dict):
                        yield {**base, **partial}

def assess(args, report):
    old, new = Document(read(args.old)), Document(read(args.new))
    versions = report["versions"]
    versions.update(old=pinned(old.doc, "version"), new=pinned(new.doc, "version"))
    reader = version_reader(old, new, args.version_policy, versions)
    checks, findings = report["checks"], report["findings"]

    def rejection(value, origin, index):
        errors = reader.sample_errors(value) if origin == "sample" else reader.validator.iter_errors(value)
        error = next(errors, None)
        if error is None:
            return False
        issue = finding(origin, error.absolute_path, "新版有效实例被旧读者拒绝")
        issue.update(index=index, rule=error.validator, schema_path=pointer(error.absolute_schema_path))
        # 只在这份实际样例恰好仅被根版本常量拒绝时细分。不能据此推断整个契约等价。
        if origin == "sample":
            version_only = (error.validator == "const" and list(error.absolute_path) == ["version"]
                            and isinstance(error.validator_value, str) and isinstance(error.instance, str)
                            and VERSION.fullmatch(error.validator_value) and VERSION.fullmatch(error.instance)
                            and next(errors, None) is None)
            issue["reason"] = "version_const" if version_only else "contract"
            if version_only:
                issue["message"] = "此样例仅被根版本号的常量约束拒绝"
        findings.append(issue)
        return True

    failed = False
    for i, pair in enumerate(zip(args.old_output, args.new_output), 1):
        original, candidate = map(read, pair)
        for name, model, row in (("旧", old, original), ("新", new, candidate)):
            problem = next(model.sample_errors(row), None)
            if problem is not None:
                raise ValueError(f"第 {i} 对{name}版样例不符合本版 Schema，位置 " + pointer(problem.absolute_path))
        failed |= rejection(candidate, "sample", i)
        checks["sample_pairs"] += 1
    if failed:
        return 1
    before, after = reader.expanded(), new.expanded()
    commands = [choices(prop(s, "command")) for s in (before, after)]
    if all(x is not None for x in commands) and any(isinstance(c, str) and c not in commands[1] for c in commands[0]):
        findings.append(finding("command_removed", ("properties", "command"), "旧命令从新版取值列表消失，请核实调用兼容性"))
    if (reader.scoped or new.scoped) and not same(reader.doc, new.doc):
        raise Review("引用与未求值属性或数组元素的作用域需要复核")
    risks = Inclusion().compare(before, after)
    checks["structural_risks"] = len(risks)
    findings.extend(risks[:50])
    if risks:
        for index, value in enumerate(islice(probes(after), LIMIT), 1):
            checks["probes"] += 1
            if not new.validator.is_valid(value):
                continue
            checks["valid_probes"] += 1
            if rejection(value, "probe", index):
                return 1
    return 10 if findings else 0


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("old", type=Path, help="旧版输出 Schema")
    parser.add_argument("new", type=Path, help="新版输出 Schema")
    parser.add_argument("--old-output", action="append", type=Path, default=[], help="旧版实际输出，可重复")
    parser.add_argument("--new-output", action="append", type=Path, default=[], help="新版实际输出，可重复")
    parser.add_argument("--version-policy", choices=["exact", "release"], default="exact",
                        help="默认逐字校验，release 仅替换旧读者根版本号常量")
    parser.add_argument("--json", action="store_true", help="输出机器报告")
    args = parser.parse_args()
    if len(args.old_output) != len(args.new_output):
        parser.error("旧版与新版实际输出须成对提供")
    report = dict(direction="new_to_old", version_policy=args.version_policy,
                  versions=dict(old=None, new=None, applied=False),
                  checks=dict(sample_pairs=0, structural_risks=0, probes=0, valid_probes=0), findings=[])
    try:
        code = assess(args, report)
    except (Review, RecursionError, ArithmeticError) as error:
        code = 10
        message = str(error) if isinstance(error, Review) else "输入嵌套过深或算术范围受限，需人工复核"
        report["findings"].append(finding("review", (), message))
    except (OSError, ValueError, re.error) as error:
        code = 4 if isinstance(error, FileNotFoundError) else 5 if isinstance(error, PermissionError) else 3
        message = str(error) if type(error) is ValueError else "无法读取本地文件或解析输入"
        report["findings"].append(finding("invalid", (), message))
    report.update(exit_code=code, compatible={0: True, 1: False}.get(code),
                  status={0: "compatible", 1: "incompatible", 10: "review"}.get(code, "invalid"))
    if args.json:
        print(json.dumps(report, ensure_ascii=False, allow_nan=False))
    else:
        print({0: "旧读者可读取新版输出", 1: "发现不兼容实例", 10: "需要人工复核"}.get(code, "输入无效"))
        if report["versions"]["applied"]:
            print("本次按发布策略调整了根版本常量")
        for item in report["findings"]:
            print(item["path"], item["message"])
    return code


if __name__ == "__main__":
    sys.stdout.reconfigure(encoding="utf-8")
    sys.exit(main())
