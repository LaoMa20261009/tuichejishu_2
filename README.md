# 螃蟹装箱计数系统

C# WinForms 上位机。操作员导入配货单后，按箱和商品规格登记放入、取出及称重。数量和流水保存在工位电脑上。

## Windows 运行与 Visual Studio 2012 开发

- 双击 TuichePacking.exe 即可打开桌面窗口。需 .NET Framework 4.5 或兼容的更高 4.x 版本，Windows 10/11 通常已经包含相应运行时。
- Visual Studio 2012 中打开仓库根目录的 TuichePacking.sln，选择「生成解决方案」或按 F5。项目使用传统 csproj、C# 5 和 .NET Framework 4.5。
- Release 输出为 PackingConsole/bin/Release/TuichePacking.exe。ExcelDataReader 3.6.0 存在仓库中并嵌入 EXE，可离线编译，分发时只需 EXE。许可证在 PackingConsole/lib/ExcelDataReader-LICENSE.txt。

## 配货单与装箱

1. 点击「导入配货单」选择 Excel（.xlsx 或 .xls）或 CSV 文件。可先使用 [附件 1 格式示例](examples/附件1格式示例.csv)。Excel 读取第一张表，CSV 支持 UTF-8 和 GB18030。
2. 首行须有「商品名称」「门店名称」「配货数量」「箱号」。可另加「订单编号」。四列格式的每个显式箱号开启独立箱任务，同门店的空白箱号续接上一箱。同一门店后续再次出现显式箱号 2，会生成另一箱。带订单编号时仍按订单、门店、箱号分组。
3. 预览并确认后，选择箱任务和商品规格，输入本次变动只数，按「放入」或「取出」。全部规格都达到目标后点击「完成装箱」，勾选「显示已完成」即可查看留档。
4. 数据保存在 %LOCALAPPDATA%\TuichePacking\packing-winforms.xml。上一版浏览器上位机的 SQLite 历史保留在原位置，本版从新的 WinForms 数据文件开始记录。

## 电子秤

选择「连接电子秤」，配置串口和波特率。支持 8N1、逐行发送十进制克数的电子秤，例如 153.2 g。选择箱后先点「去皮」，等重量稳定，输入本次变动只数并点「称重登记」。重量变化的方向决定放入或取出，流水会记录重量差。切换箱或手工调整后需重新去皮。使用其他串口协议的型号需要适配。
