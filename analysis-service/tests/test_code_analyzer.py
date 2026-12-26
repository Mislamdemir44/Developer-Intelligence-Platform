"""Tests for the multi-language analyzer (run with: python -m pytest analysis-service/tests)."""
import os
import sys

sys.path.insert(0, os.path.join(os.path.dirname(__file__), ".."))

from app.code_analyzer import analyze_file, analyze_files, is_analyzable, language_of, _mask  # noqa: E402


def rules(fa):
    return sorted({f.rule for f in fa.findings if not f.positive})


def positives(fa):
    return sorted({f.rule for f in fa.findings if f.positive})


JAVA_CONTROLLER = '''package com.shop.web;

import org.springframework.web.bind.annotation.*;
import java.security.MessageDigest;

@RestController
@RequestMapping("/api/orders")
public class OrderController {
    @Autowired
    private OrderRepository orderRepository;
    private static int counter;
    private static final String API_KEY = "sk_live_51HxQ2eLkP9aZ8vYqT3";

    @GetMapping("/search")
    public List<Order> search(@RequestParam String name) {
        // SELECT * FROM orders WHERE name = 'x' + name   <- comment must be ignored
        String sql = "SELECT * FROM orders WHERE name = '" + name + "'";
        return jdbc.query(sql, mapper);
    }

    @PostMapping
    public Order create(@RequestBody OrderRequest req) {
        counter++;
        for (Item item : req.getItems()) {
            Product p = productRepository.findById(item.getProductId()).orElseThrow();
            total += p.getPrice();
        }
        try {
            mail.send(req.getEmail());
        } catch (Exception e) {
        }
        try {
            MessageDigest md = MessageDigest.getInstance("MD5");
        } catch (Exception ex) {
            ex.printStackTrace();
        }
        return orderRepository.save(new Order());
    }

    public Order get(Long id) {
        String q = "SELECT id, total FROM orders WHERE id = ?";
        return jdbc.queryForObject(q, mapper, id);
    }
}
'''


def test_java_spring_controller():
    fa = analyze_file("src/main/java/com/shop/web/OrderController.java", JAVA_CONTROLLER)
    assert fa.language == "Java" and fa.framework and not fa.is_test
    r = rules(fa)
    for expected in ["DIP040", "DIP041", "DIP050", "DIP051", "DIP010", "DIP107", "DIP133", "DIP030", "DIP034", "DIP170"]:
        assert expected in r, (expected, r)
    assert "DIP054" in positives(fa)
    names = [f.name for f in fa.functions]
    assert names == ["search", "create", "get"], names
    create = fa.functions[1]
    assert create.cyclomatic >= 3 and create.params == 1
    # the SQL in the comment (line 16) must not produce a finding
    assert not any(f.line == 16 for f in fa.findings)
    assert fa.classes[0].name == "OrderController" and fa.classes[0].methods == 3


KOTLIN_ACTIVITY = '''package com.app.ui

import androidx.appcompat.app.AppCompatActivity
import kotlinx.coroutines.*

class MainActivity : AppCompatActivity() {
    private val db = Room.databaseBuilder(this, AppDb::class.java, "app").build()

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        val user = intent.getStringExtra("user")!!
        GlobalScope.launch {
            val items = runBlocking { api.load() }
        }
        webView.settings.javaScriptEnabled = true
        val url = "http://api.example-shop.com/items"
        lifecycleScope.launch { refresh() }
    }

    suspend fun refresh() {
        Thread.sleep(1000)
        for (id in ids) {
            db.userDao().find(id)
        }
    }
}
'''


def test_kotlin_android_activity():
    fa = analyze_file("app/src/main/java/com/app/ui/MainActivity.kt", KOTLIN_ACTIVITY)
    assert fa.language == "Kotlin" and fa.framework
    r = rules(fa)
    for expected in ["DIP102", "DIP131", "DIP132", "DIP145", "DIP146", "DIP030", "DIP060", "DIP041"]:
        assert expected in r, (expected, r)
    assert "DIP139" in positives(fa)
    assert [f.name for f in fa.functions] == ["onCreate", "refresh"]
    assert fa.functions[1].is_async


PYTHON_VIEWS = '''import pickle
import subprocess
import hashlib
import requests
from flask import Flask, request

app = Flask(__name__)
SECRET_KEY = "f8a9d7c6b5e4a3f2e1d0"
API_TOKEN_NAME = "X-Api-Token"


def search(db, name, items=[]):
    rows = db.execute(f"SELECT * FROM users WHERE name = '{name}'")
    ok = db.execute("SELECT id FROM users WHERE id = %s", (name,))
    for user_id in ids:
        db.session.query(User).get(user_id)
    out = ""
    for r in rows:
        out += "row"
    try:
        pickle.loads(request.data)
    except:
        pass
    subprocess.run("ls " + name, shell=True)
    hashlib.md5(name.encode())
    requests.get("https://x", verify=False)
    if name == None:
        return eval(name)
    return out


async def load(session) -> None:
    for url in urls:
        await session.get(url)
    requests.get("https://example.org")


def typed(a: int, b: str) -> str:
    return b * a


if __name__ == "__main__":
    app.run(debug=True)
'''


def test_python_flask_module():
    fa = analyze_file("web/views.py", PYTHON_VIEWS)
    assert fa.language == "Python" and fa.framework
    r = rules(fa)
    for expected in ["DIP040", "DIP041", "DIP050", "DIP051", "DIP060", "DIP061", "DIP100", "DIP101", "DIP010", "DIP109",
                     "DIP140", "DIP141", "DIP142", "DIP143", "DIP147", "DIP160", "DIP170"]:
        assert expected in r, (expected, r)
    assert "DIP054" in positives(fa) and "DIP190" in positives(fa)
    # the header-name constant is not a secret
    secrets = [f for f in fa.findings if f.rule == "DIP050"]
    assert len(secrets) == 1 and "SECRET_KEY" in secrets[0].message


PYTHON_TESTS = '''import pytest

def test_total():
    assert total([1, 2]) == 3

def test_raises():
    with pytest.raises(ValueError):
        total(None)

def test_nothing():
    total([1])
'''


def test_python_tests_and_assertions():
    fa = analyze_file("tests/test_pricing.py", PYTHON_TESTS)
    assert fa.is_test
    tests = {f.name: f.has_assert for f in fa.functions if f.is_test}
    assert tests == {"test_total": True, "test_raises": True, "test_nothing": False}
    assert "DIP070" in rules(fa) and "DIP071" in positives(fa)


TSX_COMPONENT = '''import React, { useEffect } from "react";

export function UserList(props: any) {
  var count = 0;
  useEffect(() => {
    document.getElementById("list")!.innerHTML = props.html;
  }, []);
  const load = async (ids: string[]) => {
    for (const id of ids) {
      const user = await api.get(`/users/${id}`);
      console.log(user);
    }
  };
  if (props.count == 3) { eval(props.code); }
  // @ts-ignore
  return <div dangerouslySetInnerHTML={{ __html: props.html }} />;
}
'''


def test_typescript_react_component():
    fa = analyze_file("web/src/UserList.tsx", TSX_COMPONENT)
    assert fa.language == "TypeScript" and fa.framework
    r = rules(fa)
    for expected in ["DIP104", "DIP105", "DIP106", "DIP120", "DIP137", "DIP140", "DIP144", "DIP160"]:
        assert expected in r, (expected, r)
    assert "DIP103" not in r  # 'var' is only reported for JavaScript
    assert {f.name for f in fa.functions} >= {"UserList", "load"}


JS_TEST = '''import { describe, it, expect } from "vitest";
describe("cart", () => {
  it("adds items", () => {
    expect(add(1)).toBe(1);
  });
  it("does nothing", () => {
    add(1);
  });
});
'''


def test_javascript_tests():
    fa = analyze_file("web/src/cart.test.js", JS_TEST)
    assert fa.is_test
    tests = {f.name: f.has_assert for f in fa.functions if f.is_test}
    assert tests == {"adds items": True, "does nothing": False}


GO_SRC = '''package store

import (
    "database/sql"
    "fmt"
)

func (s *Store) Find(name string) ([]User, error) {
    q := fmt.Sprintf("SELECT id FROM users WHERE name = '%s'", name)
    rows, _ := s.db.Query(q)
    for rows.Next() {
        s.db.QueryRow("SELECT 1")
    }
    if name == "" {
        panic("empty")
    }
    return nil, nil
}
'''


def test_go():
    fa = analyze_file("internal/store/store.go", GO_SRC)
    assert fa.language == "Go" and fa.data
    r = rules(fa)
    for expected in ["DIP040", "DIP041", "DIP108", "DIP109"]:
        assert expected in r, (expected, r)
    assert [f.name for f in fa.functions] == ["Find"]


def test_complexity_long_method_and_duplicates():
    body = "\n".join(f"        if (x == {i}) {{ y += {i}; }}" for i in range(12))
    java = f"""class A {{
    public int big(int x, int a, int b, int c, int d, int e) {{
        int y = 0;
{body}
        return y;
    }}
}}"""
    fa = analyze_file("src/A.java", java)
    r = rules(fa)
    assert "DIP001" in r and "DIP003" in r
    dup = analyze_files([("src/A.java", java, False), ("src/B.java", java.replace("class A", "class B"), False)])
    assert any(f["rule"] == "DIP005" for f in dup["src/A.java"]["findings"])


def test_nesting_and_masking():
    src = """function f(a) {
  if (a) {
    for (const x of a) {
      while (x) {
        if (x > 1) {
          try { x--; } catch (e) { log(e); }
        }
      }
    }
  }
}"""
    fa = analyze_file("a.js", src)
    assert fa.functions[0].nesting == 5
    masked = _mask('var s = "a // b"; // c\n', "JavaScript")
    assert masked.startswith('var s = "SSSSSS";') and "c" not in masked[18:]


def test_paths_and_languages():
    assert language_of("app/Main.kt") == "Kotlin" and language_of("x.py") == "Python" and language_of("a.cs") == "C#"
    assert is_analyzable("src/app.ts") and not is_analyzable("node_modules/x/index.js")
    assert not is_analyzable("web/dist/app.min.js") and not is_analyzable("types/index.d.ts")
    assert not is_analyzable("README.md")


def load_tests(loader, tests, pattern):  # noqa: ARG001 - unittest protocol
    """Lets `python -m unittest` run the plain pytest-style test functions of this module."""
    import unittest
    suite = unittest.TestSuite()
    for name, fn in sorted(globals().items()):
        if name.startswith("test_") and callable(fn):
            suite.addTest(unittest.FunctionTestCase(fn, description=name))
    return suite
