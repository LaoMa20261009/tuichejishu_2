"use strict";

const $ = id => document.getElementById(id);
let tasks = [], taskId, itemId, completed = false, selectedFile, previewVersion = 0;
let port, reader, reading, lastSample = 0, baseline, busy = false;

async function api(path, options) {
  const response = await fetch("/api/" + path, options);
  const body = await response.json();
  if (!response.ok) throw new Error(body.error || "操作失败");
  return body;
}

function notice(message, error = false) {
  $("notice").hidden = false;
  $("notice").textContent = message;
  $("notice").classList.toggle("error", error);
}

function row(values) {
  const tr = document.createElement("tr");
  for (const value of values) {
    const td = tr.insertCell();
    td.textContent = value;
  }
  return tr;
}

function card(title, detail, metric, active, select) {
  const button = document.createElement("button");
  button.className = "card";
  button.setAttribute("aria-pressed", active);
  for (const [tag, text] of [["b", title], ["small", detail], ["span", metric]]) {
    const line = document.createElement(tag);
    line.textContent = text;
    if (tag === "span") line.className = "metric";
    button.append(line);
  }
  button.onclick = () => run(select);
  return button;
}

function sum(items, prop) {
  return items.reduce((total, item) => total + item[prop], 0);
}

async function run(work) {
  if (busy) return;
  busy = true;
  syncScale();
  try {
    await work();
  } catch (error) {
    notice(error.message, true);
  } finally {
    busy = false;
    syncScale();
  }
}

async function refresh() {
  tasks = await api("tasks");
  await render();
}

async function render() {
  const shown = tasks.filter(task => Boolean(task.completed) === completed);
  const task = shown.find(entry => entry.id === taskId) || shown[0];
  if (taskId !== task?.id) baseline = undefined;
  taskId = task?.id;
  const items = task?.items || [];
  const item = items.find(entry => entry.id === itemId) || items[0];
  itemId = item?.id;
  const actual = sum(items, "actual"), target = sum(items, "target");
  $("pending").textContent = "待作业 (" + tasks.filter(entry => !entry.completed).length + ")";
  $("completed").textContent = "已完成 (" + tasks.filter(entry => entry.completed).length + ")";
  $("pending").setAttribute("aria-pressed", !completed);
  $("completed").setAttribute("aria-pressed", completed);
  $("tasks").replaceChildren(...shown.map(entry => card(
    "箱号 " + entry.box + " · " + entry.store, entry.order_no,
    sum(entry.items, "actual") + " / " + sum(entry.items, "target") + " 只",
    entry.id === taskId, async () => {
      if (taskId !== entry.id) baseline = undefined;
      taskId = entry.id;
      await render();
    })));
  if (!shown.length) {
    const empty = document.createElement("p");
    empty.className = "empty";
    empty.textContent = completed ? "暂无已完成任务" : "暂无待作业任务";
    $("tasks").append(empty);
  }
  $("totals").textContent = shown.length + " 箱 / " +
    shown.reduce((total, entry) => total + sum(entry.items, "target"), 0) + " 只";
  $("task-title").textContent = task ? "箱号 " + task.box : "装箱工作台";
  $("task-meta").textContent = task ? task.order_no + " · " + task.store : "导入配货单后选择箱任务";
  $("task-state").hidden = !task;
  $("task-state").classList.toggle("live", Boolean(task?.completed));
  $("task-state").textContent = task?.completed ? "已完成" : actual ? "作业中" : "待装箱";
  $("items").replaceChildren(...items.map(entry => card(
    entry.product, entry.actual === entry.target ? "已装齐" : "剩余 " + (entry.target - entry.actual) + " 只",
    entry.actual + " / " + entry.target + " 只", entry.id === itemId, async () => {
      itemId = entry.id;
      await render();
    })));
  $("item-meta").textContent = item?.product || "请选择规格";
  $("count").hidden = !item || completed;
  $("progress-label").textContent = "当前整箱进度　" + actual + " / " + target + " 只";
  $("progress").max = target || 1;
  $("progress").value = actual;
  $("finish").disabled = !task || completed || actual !== target;
  $("ledger").replaceChildren();
  syncScale();
  if (item) {
    const entries = await api("items/" + item.id + "/ledger");
    $("ledger").replaceChildren(...entries.map(entry => row([
      new Date(entry.created.replace(" ", "T") + "Z").toLocaleString(),
      (entry.delta > 0 ? "放入" : "取出") + " · " + (entry.source === "scale" ? "称重" : "手工"),
      (entry.delta > 0 ? "+" : "") + entry.delta,
      entry.grams === null ? "—" : entry.grams.toFixed(2) + " g",
    ])));
  }
}

async function record(delta, source, grams) {
  await api("items/" + itemId + "/ledger", {
    method: "POST", headers: {"Content-Type": "application/json"},
    body: JSON.stringify({delta, source, grams}),
  });
}

$("pending").onclick = () => run(async () => { completed = false; await refresh(); });
$("completed").onclick = () => run(async () => { completed = true; await refresh(); });
$("count").onsubmit = event => {
  event.preventDefault();
  const direction = Number(event.submitter?.value);
  run(async () => {
    await record(direction * $("quantity").valueAsNumber, "manual");
    baseline = undefined;
    await refresh();
  });
};
$("finish").onclick = () => run(async () => {
  await api("tasks/" + taskId + "/complete", {method: "POST"});
  completed = true;
  baseline = undefined;
  await refresh();
  notice("已完成装箱");
});

function upload(file, action) {
  const data = new FormData();
  data.append("file", file);
  return api("import/" + action, {method: "POST", body: data});
}

async function preview(file) {
  const version = ++previewVersion;
  selectedFile = undefined;
  $("commit").disabled = true;
  $("preview").replaceChildren();
  if (!file) { $("import-info").textContent = ""; return; }
  $("import-info").classList.remove("error");
  $("import-info").textContent = "正在解析 " + file.name;
  try {
    const result = await upload(file, "preview");
    if (version !== previewVersion) return;
    $("preview").replaceChildren(...result.rows.map(row));
    $("import-info").textContent = file.name + " · " + result.boxes + " 箱 / " +
      result.quantity + " 只 / " + result.lines + " 条规格" +
      (result.lines > result.rows.length ? "（预览前 50 条）" : "");
    selectedFile = file;
    $("commit").disabled = false;
  } catch (error) {
    if (version !== previewVersion) return;
    $("import-info").classList.add("error");
    $("import-info").textContent = error.message;
  }
}

$("open-import").onclick = () => {
  $("file").value = "";
  preview();
  $("import").showModal();
};
$("file").onchange = event => preview(event.target.files[0]);
$("drop").ondragover = event => { event.preventDefault(); $("drop").classList.add("drag"); };
$("drop").ondragleave = () => $("drop").classList.remove("drag");
$("drop").ondrop = event => {
  event.preventDefault();
  $("drop").classList.remove("drag");
  preview(event.dataTransfer.files[0]);
};
$("commit").onclick = async () => {
  if (!selectedFile) return;
  const file = selectedFile, version = previewVersion;
  $("commit").disabled = true;
  try {
    const result = await upload(file, "commit");
    if (version === previewVersion) $("import").close();
    await run(async () => { completed = false; await refresh(); });
    notice(result.duplicate ? "配货单已导入，无重复箱任务" : "已导入 " + result.boxes + " 箱");
  } catch (error) {
    if (version !== previewVersion) return;
    $("import-info").classList.add("error");
    $("import-info").textContent = error.message;
    $("commit").disabled = false;
  }
};
document.querySelectorAll("[data-close]").forEach(button => {
  button.onclick = () => button.closest("dialog").close();
});

function syncScale() {
  const online = reading !== undefined && Date.now() - lastSample < 3000;
  $("connection").textContent = online ? "电子秤在线" : port ? "串口已打开" : "电子秤未连接";
  $("connection").classList.toggle("live", online);
  $("weight").textContent = online ? (reading - (baseline ?? 0)).toFixed(2) : "—";
  $("reading-status").textContent = online
    ? (baseline === undefined ? "原始重量 · 登记前请去皮" : "去皮后重量") : "等待电子秤数据";
  $("tare").disabled = !online || !taskId || completed || busy;
  $("capture").disabled = !online || baseline === undefined || busy;
}
$("hardware").onclick = () => $("device").showModal();
$("tare").onclick = () => { baseline = reading; syncScale(); };
$("capture").onclick = () => run(async () => {
  if (!$("count").reportValidity()) return;
  const sample = reading, change = Number((sample - baseline).toFixed(2));
  if (!change) throw new Error("未检测到重量变动");
  await record(Math.sign(change) * $("quantity").valueAsNumber, "scale", change);
  baseline = port ? sample : undefined;
  await refresh();
});

$("connect").onclick = async () => {
  if (!navigator.serial) {
    $("device-info").textContent = "当前浏览器不支持此功能，请在本机使用 Chrome 或 Edge。";
    return;
  }
  $("connect").disabled = true;
  let opened;
  try {
    const selected = await navigator.serial.requestPort();
    await selected.open({baudRate: Number($("baud").value)});
    opened = selected;
    port = selected;
    $("disconnect").disabled = false;
    $("device-info").textContent = "串口已打开，等待克数数据";
    reader = port.readable.getReader();
    const decoder = new TextDecoder();
    let buffer = "";
    while (true) {
      const {value, done} = await reader.read();
      if (done) break;
      buffer += decoder.decode(value, {stream: true});
      const lines = buffer.split(/[\r\n]+/);
      buffer = lines.pop().slice(-128);
      for (const line of lines) {
        const match = /^\s*([+-]?\d+(?:\.\d+)?)\s*g?\s*$/i.exec(line);
        if (!match || Math.abs(Number(match[1])) > 1e7) continue;
        reading = Number(match[1]);
        lastSample = Date.now();
        $("device-info").textContent = "已收到称重数据";
      }
      syncScale();
    }
    $("device-info").textContent = "串口已断开";
  } catch (error) {
    $("device-info").textContent = "串口连接结束：" + error.message;
  } finally {
    if (reader) reader.releaseLock();
    reader = undefined;
    if (opened) {
      try { await opened.close(); } catch { /* The device may already be gone. */ }
    }
    port = reading = baseline = undefined;
    $("connect").disabled = false;
    $("disconnect").disabled = true;
    syncScale();
  }
};
$("disconnect").onclick = async () => {
  try { await reader?.cancel(); } catch (error) { $("device-info").textContent = error.message; }
};
setInterval(syncScale, 500);
run(refresh);
