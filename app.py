import csv
import hashlib
import io
import json
import os
import sqlite3
from contextlib import closing, contextmanager
from pathlib import Path
from zipfile import BadZipFile, ZipFile

import xlrd
from flask import Flask, jsonify, request
from openpyxl import load_workbook
from openpyxl.utils.exceptions import InvalidFileException
from defusedxml.common import DefusedXmlException
from xml.etree.ElementTree import ParseError

app = Flask(__name__, static_url_path="")
LIMIT = 20 * 1024 * 1024
app.config["MAX_CONTENT_LENGTH"] = LIMIT + 65536
DATABASE = Path(os.environ.get("PACKING_DB", Path(__file__).parent / "data/packing.sqlite3"))
HEADERS = ("订单编号", "商品名称", "门店名称", "配货数量", "箱号")


@contextmanager
def database(write=False):
    DATABASE.parent.mkdir(parents=True, exist_ok=True)
    with closing(sqlite3.connect(DATABASE)) as db, db:
        db.row_factory = sqlite3.Row
        db.execute("PRAGMA foreign_keys = ON")
        db.executescript("""
            CREATE TABLE IF NOT EXISTS tasks (
                id INTEGER PRIMARY KEY, order_no TEXT NOT NULL, store TEXT NOT NULL,
                box TEXT NOT NULL, completed TEXT, UNIQUE(order_no, store, box)
            );
            CREATE TABLE IF NOT EXISTS items (
                id INTEGER PRIMARY KEY, task_id INTEGER NOT NULL REFERENCES tasks(id),
                product TEXT NOT NULL, target INTEGER NOT NULL
            );
            CREATE TABLE IF NOT EXISTS ledger (
                id INTEGER PRIMARY KEY, item_id INTEGER NOT NULL REFERENCES items(id),
                delta INTEGER NOT NULL, source TEXT NOT NULL, grams REAL,
                created TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP
            );
            CREATE INDEX IF NOT EXISTS items_task ON items(task_id);
            CREATE INDEX IF NOT EXISTS ledger_item ON ledger(item_id);
            CREATE TABLE IF NOT EXISTS imports (digest TEXT PRIMARY KEY);
        """)
        db.execute("BEGIN IMMEDIATE" if write else "BEGIN")
        yield db


def file_rows(name, content):
    suffix = Path(name).suffix.lower()
    if suffix == ".csv":
        try:
            decoded = content.decode("utf-8-sig")
        except UnicodeDecodeError:
            decoded = content.decode("gb18030")
        yield from csv.reader(io.StringIO(decoded, newline=""), strict=True)
    elif suffix == ".xlsx":
        with ZipFile(io.BytesIO(content)) as archive:
            if sum(entry.file_size for entry in archive.infolist()) > 100 * 1024 * 1024:
                raise ValueError("Excel 解压后超过 100 MB")
        workbook = load_workbook(io.BytesIO(content), read_only=True, data_only=True, keep_links=False)
        try:
            yield from workbook.worksheets[0].iter_rows(values_only=True)
        finally:
            workbook.close()
    elif suffix == ".xls":
        workbook = xlrd.open_workbook(file_contents=content, on_demand=True)
        try:
            yield from workbook.sheet_by_index(0).get_rows()
        finally:
            workbook.release_resources()
    else:
        raise ValueError("请选择 .xlsx、.xls 或 .csv 文件")


def cell_text(cell):
    if isinstance(cell, xlrd.sheet.Cell):
        cell = cell.value
    if isinstance(cell, float) and cell.is_integer():
        return str(int(cell))
    return str(cell).strip() if cell is not None else ""


def read_sheet():
    file = request.files.get("file")
    if file is None or not file.filename:
        raise ValueError("请选择配货单文件")
    content = file.read(LIMIT + 1)
    if not content or len(content) > LIMIT:
        raise ValueError("文件不能为空，且不得超过 20 MB")
    rows = file_rows(file.filename, content)
    with closing(rows):
        headers = [cell_text(value) for value in next(rows, ())]
        if any(headers.count(key) != 1 for key in HEADERS[1:]) or headers.count(HEADERS[0]) > 1:
            raise ValueError("首行须各包含一列商品名称、门店名称、配货数量、箱号")
        has_order = HEADERS[0] in headers
        positions = [headers.index(key) if key in headers else None for key in HEADERS]
        merged = {}
        occurrences = {}
        current_box = None
        for number, row in enumerate(rows, 2):
            if number > 10001:
                raise ValueError("最多支持 10,000 行配货明细")
            values = [cell_text(value) for value in row]
            if not any(values):
                current_box = None
                continue
            order, product, store, quantity, box = [
                values[index] if index is not None and index < len(values) else "" for index in positions
            ]
            if any(not value or len(value) > 200 for value in (product, store)) or len(box) > 200:
                raise ValueError(f"第 {number} 行：商品和门店必填，字段最多 200 字符")
            if has_order and (not order or len(order) > 200):
                raise ValueError(f"第 {number} 行：订单编号必填，最多 200 字符")
            if box:
                key = order, store, box
                if has_order:
                    current_box = key
                else:
                    occurrence = occurrences.get(key, 0) + 1
                    occurrences[key] = occurrence
                    label = box if occurrence == 1 else f"{box}（第 {occurrence} 箱）"
                    current_box = order, store, label
            elif current_box is None or current_box[:2] != (order, store):
                raise ValueError(f"第 {number} 行：缺少箱号，且无法接续上一行的箱")
            if not (quantity.isascii() and quantity.isdecimal() and len(quantity) <= 6):
                raise ValueError(f"第 {number} 行：配货数量须为 1–999999 的整数")
            count = int(quantity)
            if count < 1:
                raise ValueError(f"第 {number} 行：配货数量须大于 0")
            key = (*current_box, product)
            merged[key] = merged.get(key, 0) + count
    if not merged:
        raise ValueError("文件没有配货明细")
    rows = [(*key, count) for key, count in (sorted(merged.items()) if has_order else merged.items())]
    digest = hashlib.sha256(json.dumps(rows, ensure_ascii=False).encode()).hexdigest()
    if not has_order:
        batch = "配货批次 " + digest[:12].upper()
        rows = [(batch, *row[1:]) for row in rows]
    return rows, digest


@app.errorhandler(ValueError)
def invalid(error):
    return jsonify(error=str(error)), 400


@app.errorhandler(413)
def too_large(_error):
    return jsonify(error="单个文件不得超过 20 MB"), 413


@app.get("/")
def index():
    return app.send_static_file("index.html")


@app.post("/api/import/<action>")
def import_sheet(action):
    if action not in {"preview", "commit"}:
        return jsonify(error="未知导入操作"), 404
    try:
        rows, digest = read_sheet()
    except (UnicodeError, csv.Error, BadZipFile, InvalidFileException, ParseError,
            DefusedXmlException, xlrd.XLRDError, KeyError, IndexError, OSError) as error:
        raise ValueError("无法读取配货单，请检查文件格式和内容") from error
    groups = {}
    for order, store, box, product, count in rows:
        groups.setdefault((order, store, box), []).append((product, count))
    if action == "preview":
        return jsonify(rows=rows[:50], lines=len(rows), boxes=len(groups),
                       quantity=sum(row[-1] for row in rows))
    with database(write=True) as db:
        if db.execute("SELECT 1 FROM imports WHERE digest = ?", (digest,)).fetchone():
            return jsonify(boxes=0, duplicate=True)
        for (order, store, box), items in groups.items():
            if db.execute("SELECT 1 FROM tasks WHERE order_no=? AND store=? AND box=?",
                          (order, store, box)).fetchone():
                return jsonify(error=f"订单 {order} 的 {store} / 箱号 {box} 已存在，整批未导入"), 409
        for key, items in groups.items():
            task = db.execute("INSERT INTO tasks(order_no, store, box) VALUES (?, ?, ?)", key)
            db.executemany("INSERT INTO items(task_id, product, target) VALUES (?, ?, ?)",
                           [(task.lastrowid, product, count) for product, count in items])
        db.execute("INSERT INTO imports VALUES (?)", (digest,))
    return jsonify(boxes=len(groups), duplicate=False)


ITEMS_QUERY = """
    SELECT items.*, COALESCE(SUM(ledger.delta), 0) AS actual FROM items
    LEFT JOIN ledger ON ledger.item_id = items.id
"""


@app.get("/api/tasks")
def tasks():
    with database() as db:
        result = {row["id"]: dict(row, items=[]) for row in
                  db.execute("SELECT * FROM tasks ORDER BY id")}
        for row in db.execute(ITEMS_QUERY + " GROUP BY items.id ORDER BY items.id"):
            result[row["task_id"]]["items"].append(dict(row))
    return jsonify(list(result.values()))


@app.get("/api/items/<int:item_id>/ledger")
def ledger(item_id):
    with database() as db:
        rows = db.execute("SELECT * FROM ledger WHERE item_id=? ORDER BY id DESC LIMIT 200",
                          (item_id,))
        return jsonify([dict(row) for row in rows])


@app.post("/api/items/<int:item_id>/ledger")
def record(item_id):
    payload = request.get_json()
    if not isinstance(payload, dict):
        raise ValueError("计数数据格式错误")
    delta, source, grams = payload.get("delta"), payload.get("source"), payload.get("grams")
    if type(delta) is not int or not 0 < abs(delta) <= 999999 or source not in ("manual", "scale"):
        raise ValueError("请输入有效的变动只数")
    if source == "scale":
        if type(grams) not in (int, float) or not 0 < abs(grams) <= 1e7 or grams * delta <= 0:
            raise ValueError("称重变动与计数方向不一致")
    else:
        grams = None
    with database(write=True) as db:
        item = db.execute(ITEMS_QUERY + " WHERE items.id=? GROUP BY items.id", (item_id,)).fetchone()
        if item is None:
            return jsonify(error="规格不存在"), 404
        task = db.execute("SELECT completed FROM tasks WHERE id=?", (item["task_id"],)).fetchone()
        if task["completed"]:
            return jsonify(error="已完成的箱子不能修改"), 409
        if not 0 <= item["actual"] + delta <= item["target"]:
            raise ValueError("调整后的数量须介于 0 和该规格的目标数量之间")
        db.execute("INSERT INTO ledger(item_id, delta, source, grams) VALUES (?, ?, ?, ?)",
                   (item_id, delta, source, grams))
    return jsonify(ok=True)


@app.post("/api/tasks/<int:task_id>/complete")
def complete(task_id):
    with database(write=True) as db:
        task = db.execute("SELECT completed FROM tasks WHERE id=?", (task_id,)).fetchone()
        if task is None:
            return jsonify(error="箱任务不存在"), 404
        items = db.execute(ITEMS_QUERY + " WHERE task_id=? GROUP BY items.id", (task_id,)).fetchall()
        if not items or any(item["actual"] != item["target"] for item in items):
            return jsonify(error="每种规格都达到目标数量后才能完成装箱"), 409
        if not task["completed"]:
            db.execute("UPDATE tasks SET completed=CURRENT_TIMESTAMP WHERE id=?", (task_id,))
    return jsonify(ok=True)
