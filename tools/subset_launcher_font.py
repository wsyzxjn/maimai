"""Regenerate the launcher's bundled WebGL font with fontTools."""
from pathlib import Path

from fontTools import subset
from fontTools.ttLib import TTFont


def main():
    assets = Path(__file__).resolve().parents[1] / "Assets"
    resources = assets / "CrossPlatform/Launcher/Resources"
    characters = set(map(chr, range(0x20, 0x7F)))
    characters.update("，。！？；：、（）【】《》“”‘’…—￥％～·「」『』")
    characters.update("连接断开成功失败加载中已完成重试超时取消确定返回保存设置网络错误服务器无效版本更新下载正在等待权限不足文件损坏")
    characters.update("请求响应异常认证拒绝访问会话过期登录退出离线同步冲突主机地址域名解析代理端口协议安全证书校验签名配置格式参数路径目录缓存空间磁盘内存容量读取写入缺失损坏过大过小占用阻塞解压导入初始化渲染画面遮罩字体图集音频视频设备驱动浏览器页面窗口分辨率横屏竖屏刷新暂停恢复网络延迟速度剩余时间未知原因详情复制反馈重新启动")
    sources = list((assets / "CrossPlatform").rglob("*.cs"))
    sources.extend(path for path in (assets / "WebGLTemplates").rglob("*")
                   if path.is_file() and path.suffix != ".meta")
    for path in sources:
        try:
            characters.update(path.read_text(encoding="utf-8"))
        except UnicodeDecodeError:
            if path.suffix == ".cs":
                raise
            # Templates may include binary images alongside their text files.
    output = resources / "NotoSansSC-Bold-Web.otf"
    with TTFont(resources / "NotoSansSC-Bold.otf", recalcTimestamp=False) as font:
        wanted = {ord(c) for c in characters if c.isprintable()}
        missing = wanted - font.getBestCmap().keys()
        subsetter = subset.Subsetter()
        subsetter.populate(unicodes=wanted)
        subsetter.subset(font)
        font.save(output)
    print(f"{output.name}: {len(wanted) - len(missing)} codepoints, {output.stat().st_size:,} bytes")
    if missing:
        print("Absent from source font:", " ".join(f"U+{n:04X}" for n in sorted(missing)))


if __name__ == "__main__":
    main()
