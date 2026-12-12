"""跨版本输出检查的方向、反例与边界回归。只写本次临时夹具。"""
from contextlib import redirect_stderr, redirect_stdout
from copy import deepcopy
from io import StringIO
import json
import hashlib
from pathlib import Path
import runpy
import subprocess
import sys
from tempfile import TemporaryDirectory
import unittest
from unittest.mock import patch


SCRIPT = Path(__file__).with_name("schema-compat.py").resolve()
MAIN = runpy.run_path(str(SCRIPT))["main"]
ROOT = SCRIPT.parents[2]


def envelope(version, value):
    return {"type": "object", "required": ["tool", "version", "command", "result"],
            "properties": {"tool": {"const": "demo"}, "version": {"const": version},
                           "command": {"enum": ["list", "show"]}, "result": value}}


def output(version, result):
    return {"tool": "demo", "command": "list", "version": version, "result": result}


class Compatibility(unittest.TestCase):
    def setUp(self):
        private = TemporaryDirectory(prefix="xutils-schema-")
        self.addCleanup(private.cleanup)
        self.root = Path(private.name)

    def save(self, name, value):
        path = self.root / name
        path.write_text(json.dumps(value, ensure_ascii=False), encoding="utf-8")
        return str(path)

    def run_case(self, old, new, expected, *samples, policy="exact"):
        args = [str(SCRIPT), self.save("old", old), self.save("new", new), "--json", "--version-policy", policy]
        for i, (before, after) in enumerate(samples):
            args.extend(["--old-output", self.save(f"a{i}", before), "--new-output", self.save(f"b{i}", after)])
        out, err = StringIO(), StringIO()
        with patch.object(sys, "argv", args), redirect_stdout(out), redirect_stderr(err):
            code = MAIN()
        self.assertEqual(err.getvalue(), "")
        self.assertEqual(code, expected, out.getvalue())
        result = json.loads(out.getvalue())
        self.assertEqual(result["exit_code"], expected)
        self.assertIs(result["compatible"], {0: True, 1: False}.get(expected))
        if code == 1:
            self.assertTrue(any(f["code"] in {"sample", "probe"} for f in result["findings"]))
        return result

    def test_reader_direction(self):
        for broad, narrow in [
            (True, False), ({"type": "number"}, {"type": "integer"}),
            ({"type": ["null", "string"]}, {"type": "string"}),
            ({"type": "integer", "minimum": 0}, {"type": "integer", "minimum": 1}),
            ({"type": "string", "maxLength": 9}, {"type": "string", "maxLength": 3}),
            ({"enum": ["a", "b"]}, {"const": "a"}),
            ({"type": "array", "items": {}}, {"type": "array", "items": {"type": "integer"}}),
            ({"type": "array"}, {"type": "array", "minItems": 1, "uniqueItems": True}),
        ]:
            with self.subTest(old=broad, new=narrow):
                self.run_case(broad, narrow, 0)
                self.run_case(narrow, broad, 1)
        self.run_case({"const": 1}, {"const": True}, 1)

    def test_objects(self):
        old = {"type": "object", "required": ["id"], "properties": {"id": {"type": "integer"}}}
        extended = deepcopy(old)
        extended["properties"]["note"] = {"type": "string"}
        extended["required"].append("note")
        self.run_case(old, extended, 0)
        self.run_case(extended, old, 1)
        self.run_case(dict(old, additionalProperties=False), extended, 1)
        self.run_case(dict(old, additionalProperties={"type": "integer"}), extended, 1)
        self.run_case(old, dict(old, required=[]), 1)
        self.run_case(old, dict(old, properties={}), 1)

    def test_versions(self):
        old, new = envelope("1.0.0", {}), envelope("1.1.0", {})
        self.run_case(old, new, 1)
        adjusted = self.run_case(old, new, 0, policy="release")
        self.assertTrue(adjusted["versions"]["applied"])
        changed = deepcopy(new)
        changed["properties"]["tool"]["const"] = "other"
        self.assertFalse(self.run_case(old, changed, 1, policy="release")["versions"]["applied"])
        link = {"$ref": "#/properties/version"}
        result = self.run_case(envelope("1.0.0", link), envelope("1.1.0", link), 1, policy="release")
        self.assertFalse(result["versions"]["applied"])
        self.run_case(envelope("1.0.0", {"const": "v1"}), envelope("1.1.0", {"const": "v2"}), 1,
                      policy="release")
        self.run_case(envelope("1.0", {}), envelope("1.1", {}), 1, policy="release")

    def test_samples(self):
        old, new = envelope("1.0.0", {"type": "string"}), envelope("1.0.1", {})
        before = output("1.0.0", "有效")
        allowed = output("1.0.1", "仍可读")
        bad = output("1.0.1", {"private": "敏感值不回显"})
        result = self.run_case(old, new, 1, (before, allowed), (before, bad), policy="release")
        self.assertEqual(result["checks"]["sample_pairs"], 2)
        self.assertEqual(result["findings"][0]["index"], 2)
        self.assertNotIn("敏感值", json.dumps(result, ensure_ascii=False))
        self.run_case(old, new, 3, (before, before), policy="release")
        self.run_case(old, new, 3, (bad, allowed), policy="release")

    def test_commands(self):
        old = envelope("1.0.0", {})
        new = deepcopy(old)
        new["properties"]["command"]["enum"].append("delete")
        self.run_case(old, new, 1)
        result = self.run_case(new, old, 10)
        self.assertEqual(result["findings"][0]["code"], "command_removed")

    def test_combinations(self):
        text = {"type": "string"}
        union = {"anyOf": [text, {"type": "null"}]}
        self.run_case(union, text, 0)
        self.run_case(text, union, 1)
        self.run_case({"allOf": [text]}, {"allOf": [text, {"minLength": 2}]}, 0)
        old = {"type": "string", "if": {"const": "a"}, "then": False}
        self.run_case(old, {"type": "string"}, 1)
        self.run_case({"oneOf": [text, {"type": "number"}]}, {"oneOf": [text, {"type": "integer"}]}, 10)
        # 样例通过也不能证明两个不同正则等价。
        self.run_case({"type": "string", "pattern": "^xyz"}, {"type": "string", "pattern": "^xyz1"},
                      10, ("xyz", "xyz1"))

    def test_references(self):
        old = {"$ref": "#/$defs/a~1b~0", "$defs": {"a/b~": {"type": "number"}}}
        new = {"$ref": "#/$defs/a~1b~0", "$defs": {"a/b~": {"type": "string"}}}
        self.run_case(old, new, 1)
        self.run_case(old, {"$ref": "#/$defs/percent%20name", "$defs": {"percent name": {"type": "integer"}}}, 0)
        self.run_case({"$ref": "#/$defs/a/anyOf/0", "$defs": {"a": {"anyOf": [True]}}}, old, 0)
        self.run_case(old, {"$ref": "#/$defs/nope"}, 3)
        self.run_case(old, {"$ref": "#"}, 10)
        self.run_case(old, {"$defs": {"x": {"$ref": "#/$defs/y"}, "y": {"$ref": "#/$defs/x"}}}, 10)
        with patch("socket.socket", side_effect=AssertionError("禁止网络访问")):
            for ref in ("file:///missing", "https://example.invalid/not-a-schema", "other.json"):
                self.run_case(old, {"$defs": {"unused": {"$ref": ref}}}, 3)
                self.run_case({"$dynamicRef": ref}, new, 3)

    def test_scope_and_limits(self):
        definitions = {"bag": {"properties": {"a": True}}}
        ref = {"$ref": "#/$defs/bag"}
        old = {"$defs": definitions, "allOf": [ref, {"unevaluatedProperties": False}]}
        new = {"$defs": definitions, **ref, "unevaluatedProperties": False}
        self.run_case(old, new, 10)
        self.run_case(old, new, 1, ({}, {"a": 1}))
        definitions = {"0": {"type": "integer"}}
        for i in range(1, 22):
            definitions[str(i)] = {"anyOf": [{"$ref": f"#/$defs/{i-1}"}] * 2}
        self.run_case({}, {"$defs": definitions, "$ref": "#/$defs/21"}, 10)
        self.run_case({"type": "object"}, {"$id": "urn:example:object", "type": "object", "title": "新标题"}, 0)
        old, new = envelope("1.0.0", {}), envelope("1.0.1", {})
        report = self.run_case(old, new, 0, (output("1.0.0", "abc"), output("1.0.1", 5)), policy="release")
        self.assertEqual(report["checks"]["sample_pairs"], 1)

    def test_recursive_samples_before_static_review(self):
        def recursive(version, value):
            entry = {"type": "object", "required": ["item", "children"],
                     "properties": {"item": value, "children": {
                         "type": "array", "items": {"$ref": "#/$defs/node"}}}}
            # 根通过引用间接取得版本常量，release 也必须保留。
            return {"$ref": "#/$defs/body", "$defs": {
                "body": envelope(version, {"$ref": "#/$defs/node"}), "node": entry}}

        old = recursive("1.0.0", {"type": "integer"})
        new = recursive("1.1.0", {})
        tree = {"item": 3, "children": [{"item": 1, "children": []}]}
        before = output("1.0.0", tree)
        after = output("1.1.0", tree)
        reviewed = self.run_case(old, old, 10, (before, before))
        self.assertEqual(reviewed["checks"]["sample_pairs"], 1)
        self.assertEqual(reviewed["findings"][0]["code"], "review")
        for policy in ("exact", "release"):
            result = self.run_case(old, new, 1, (before, after), policy=policy)
            self.assertEqual(result["findings"][0]["reason"], "version_const")
            self.assertFalse(result["versions"]["applied"])
        bad = deepcopy(after)
        bad["result"]["children"][0]["item"] = "不回显"
        result = self.run_case(old, new, 1, (before, bad))
        self.assertEqual(result["findings"][0]["reason"], "contract")
        self.assertNotIn("不回显", json.dumps(result, ensure_ascii=False))
        self.run_case(old, old, 3, (before, output("1.0.0", bad["result"])))

    def test_sample_recursion_guards(self):
        cases = [({"$ref": "#"}, {}), ({"not": {"$ref": "#"}}, 5),
                 ({"dependentSchemas": {"x": {"$ref": "#"}}}, {"x": 1}),
                 ({"properties": {"x": {"$ref": "#/properties/x"}}}, {"x": []})]
        cases.append(({"items": {"$ref": "#"}, "unevaluatedItems": False}, [[]]))
        guarded = {"properties": {"x": {"$ref": "#/properties/x"}}}
        result = self.run_case(guarded, {}, 10, ({}, {"x": []}))
        self.assertEqual(result["checks"]["sample_pairs"], 0)
        diamond = {"0": {"type": "integer"}}
        for i in range(1, 22):
            diamond[str(i)] = {"allOf": [{"$ref": f"#/$defs/{i-1}"}] * 2}
        cases.append(({"$defs": diamond, "$ref": "#/$defs/21"}, 3))
        deep = []
        for _ in range(105):
            deep = [deep]
        cases.append(({"items": {"$ref": "#"}}, deep))
        for schema, sample in cases:
            with self.subTest(schema=schema):
                result = self.run_case({}, schema, 10, ({}, sample))
                self.assertEqual(result["checks"]["sample_pairs"], 0)
                self.assertEqual(result["findings"][0]["code"], "review")
        with patch("socket.socket", side_effect=AssertionError("禁止网络访问")):
            self.run_case({}, {"$ref": "https://example.invalid/schema"}, 3, ({}, {}))
            self.run_case({}, {"$dynamicRef": "#"}, 10, ({}, {}))

    def test_repository_contract(self):
        # 使用仓库中的实际 Schema，并在内存副本中模拟一个命令的结果类型改变。
        doc = json.loads((ROOT / "docs/schemas/hashx-output.schema.json").read_text(encoding="utf-8"))
        new = deepcopy(doc)
        new["$defs"]["hash"]["properties"]["files"] = {"type": "string"}
        version = doc["properties"]["version"]["const"]
        row = dict(path="-", size=3, hash=hashlib.sha256(b"abc").hexdigest(), ok=True, error=None)
        before = dict(tool="hashx", version=version, command="hash", ok=True, error=None,
                      result=dict(algorithm="sha256", files=[row]))
        after = dict(before, result=dict(algorithm="sha256", files="changed"))
        result = self.run_case(doc, new, 1, (before, after))
        self.assertEqual(result["findings"][0]["code"], "sample")

    def test_process_and_errors(self):
        valid = self.save("valid", {"type": "integer"})
        invalid = self.root / "broken"
        invalid.write_text('{"type":"object","type":"integer"}', encoding="utf-8")
        for args, code in [([valid, valid], 0), ([valid, invalid], 3), ([valid, self.root / "missing"], 4),
                           ([valid, valid, "--old-output", valid], 2)]:
            proc = subprocess.run([sys.executable, "-B", str(SCRIPT), *args, "--json"], capture_output=True, timeout=15)
            self.assertEqual(proc.returncode, code, proc.stderr)
            if code == 2:
                self.assertFalse(proc.stdout)
            else:
                self.assertEqual(json.loads(proc.stdout)["exit_code"], code)
        self.run_case({"type": "invalid"}, True, 3)
        self.run_case({}, {"$schema": "https://example.invalid/custom"}, 3)


if __name__ == "__main__":
    unittest.main()
