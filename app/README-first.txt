ClashGuard 托盘程序 —— 先看这里

1. 别放在桌面上运行
   把整个 ClashGuard 文件夹（连同 scripts、config）放到 D:\ClashGuard 这类位置。
   金山毒霸等杀软会限制桌面上的程序：读不到防火墙、它启动的脚本也会被拦。

2. 双击 ClashGuard.exe
   右下角会出现一个盾牌图标：
     绿色 √  保护中
     橙色 !  需要注意（比如节点挂了、TUN 没开；这时不会漏 IP）
     橙色 —  断网保护已关闭
     红色 !  检测到泄漏或保护异常
     灰色 —  还没部署
   单击图标看详情，右键看菜单（关闭/开启保护、恢复到部署前、运行验收、导出诊断包）。
   第一次运行会设为开机自启，并在桌面放一个「ClashGuard 恢复网络」快捷方式。

3. 还没部署过？
   先按 README.md 部署（把 README 里那段话发给 AI，或按 docs\INSTALL.md 手动做）。
   托盘程序只负责日常查看和开关，不负责第一次部署。

4. 断网了
   先打开 Clash Verge 等 1 分钟；不行就在托盘里点「关闭保护」；
   托盘打不开就双击桌面「ClashGuard 恢复网络」，弹窗里点「是」。
   再不行看 docs\emergency.md。

5. 有问题
   托盘右键 →「导出诊断包」，把桌面上的 zip 发到 GitHub Issues：
   https://github.com/Bigcheese18/ClashGuard-Windows/issues
   诊断包不含节点配置，密码、节点地址、用户名已替换，公网 IP 只保留前两段。
