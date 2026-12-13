"""VIAVI MAP-300 / mOPM 光功率计 SCPI socket 驱动（仅依赖标准库）。

连接方式（已在本机 192.168.5.5 实测通过）：
  - CMR（机箱控制器）: TCP 8100，用于 *IDN? 和 :SYSTem:LAYout:PORT? 查询各模块端口
  - 模块（mOPM/mVOA/mOSW/mBBS）: 每个模块独立 TCP 端口，通常 820x（x 为槽位）
  - 直连模块 socket 时命令不带机箱号和槽位号，只需带“器件/通道号”

已验证的 mOPM-C1 命令（固件 3.7.8）：
  :FETCh:POWer? <ch>                 读取光功率（单位见 :SENSe:POWer:UNIT?）
  :SENSe:POWer:UNIT <ch>,<0|1>       0=dBm，1=W
  :SENSe:POWer:WAVelength <ch>,<nm>  设置波长
  :SENSe:POWer:ATIMe <ch>,<s>        平均时间（秒）
  :SENSe:POWer:RANGe:AUTO <ch>,<0|1> 自动量程
  :SENSe:POWer:OFFSet <ch>,<dB>      显示偏置
  :SYSTem:ERRor?                     读取错误队列
"""
import socket
import statistics
import time
from datetime import datetime


class ScpiSocket:
    """基于 TCP 裸 socket 的 SCPI 通道（行结束符 \\n）。"""

    def __init__(self, host, port, timeout=3.0):
        self.host = host
        self.port = port
        self.sock = socket.create_connection((host, port), timeout=timeout)
        self.sock.settimeout(timeout)
        self._buf = b""

    def write(self, cmd):
        self.sock.sendall((cmd + "\n").encode("ascii"))

    def read(self):
        while b"\n" not in self._buf:
            chunk = self.sock.recv(4096)
            if not chunk:
                raise ConnectionError(f"{self.host}:{self.port} 连接被关闭")
            self._buf += chunk
        line, self._buf = self._buf.split(b"\n", 1)
        return line.decode("ascii", "replace").strip()

    def query(self, cmd):
        self.write(cmd)
        return self.read()

    def try_query(self, cmd, timeout=1.0):
        """查询失败（无响应/超时）时返回 None，用于能力探测。"""
        old = self.sock.gettimeout()
        self.sock.settimeout(timeout)
        try:
            return self.query(cmd)
        except socket.timeout:
            return None
        finally:
            self.sock.settimeout(old)

    def query_float(self, cmd):
        return float(self.query(cmd).split(",")[0])

    def error(self):
        return self.query(":SYSTem:ERRor?")

    def drain_errors(self, maxn=10):
        """清空错误队列，返回被清除的条目。"""
        cleared = []
        for _ in range(maxn):
            msg = self.try_query(":SYSTem:ERRor?", timeout=0.5)
            if not msg or msg.startswith("0,"):
                break
            cleared.append(msg)
        return cleared

    def close(self):
        try:
            self.sock.close()
        except OSError:
            pass

    def __enter__(self):
        return self

    def __exit__(self, *exc):
        self.close()


def cmr_layout(host, cmr_port=8100):
    """查询机箱槽位布局，返回 (idn, 原始布局字符串)。"""
    with ScpiSocket(host, cmr_port) as cmr:
        return cmr.query("*IDN?"), cmr.query(":SYSTem:LAYout:PORT?")


def find_port(host, module_type="OPM", cmr_port=8100):
    """按模块类型在布局中查找第一个匹配的 TCP 端口（如 OPM -> 8203）。"""
    _, raw = cmr_layout(host, cmr_port)
    tokens = raw.split()
    for i, tok in enumerate(tokens):
        if tok.upper() == module_type.upper() and i + 1 < len(tokens):
            port = tokens[i + 1].split(",")[0]
            return int(port)
    raise LookupError(f"布局中未找到 {module_type}：{raw}")


class Opm:
    """mOPM 光功率计模块。"""

    def __init__(self, host, port, timeout=3.0):
        self.io = ScpiSocket(host, port, timeout)
        self.idn = self.io.query("*IDN?")
        self.channel_count = 2 if self.io.try_query(":SENSe:POWer:WAVelength? 2") else 1
        if self.channel_count == 1:  # 单通道模块会留下一条 -227，顺手清掉
            self.io.drain_errors()

    # ---- 配置 ----
    def set_unit_dbm(self, ch=1):
        self.io.write(f":SENSe:POWer:UNIT {ch},0")

    def set_wavelength(self, nm, ch=1):
        self.io.write(f":SENSe:POWer:WAVelength {ch},{nm}")

    def get_wavelength(self, ch=1):
        return self.io.query_float(f":SENSe:POWer:WAVelength? {ch}")

    def set_averaging(self, seconds, ch=1):
        self.io.write(f":SENSe:POWer:ATIMe {ch},{seconds}")

    def get_averaging(self, ch=1):
        return self.io.query_float(f":SENSe:POWer:ATIMe? {ch}")

    def set_auto_range(self, enable, ch=1):
        self.io.write(f":SENSe:POWer:RANGe:AUTO {ch},{1 if enable else 0}")

    def set_offset_db(self, db, ch=1):
        self.io.write(f":SENSe:POWer:OFFSet {ch},{db}")

    # ---- 测量 ----
    def read(self, ch=1):
        """单次读取，返回当前单位下的数值（默认 dBm）。"""
        return float(self.io.query(f":FETCh:POWer? {ch}"))

    def read_avg(self, ch=1, samples=5, interval=0.05):
        """连续采样求均值，返回 (mean, std, values)。"""
        values = []
        for _ in range(samples):
            values.append(self.read(ch))
            if interval:
                time.sleep(interval)
        mean = statistics.fmean(values)
        std = statistics.pstdev(values) if len(values) > 1 else 0.0
        return mean, std, values

    def read_frames(self, ch=1, samples=5, interval=0.05):
        """逐帧采样并记录时间戳，返回 [(datetime, value), ...]。"""
        frames = []
        for _ in range(samples):
            frames.append((datetime.now(), self.read(ch)))
            if interval:
                time.sleep(interval)
        return frames

    def error(self):
        return self.io.error()

    def close(self):
        self.io.close()

    def __enter__(self):
        return self

    def __exit__(self, *exc):
        self.close()


class Voa:
    """mVOA-C1 可编程光衰减器模块。

    :OUTPut:ATTenuation <dev>,<dB>   设置衰减（dev 从 1 开始）
    :OUTPut:ATTenuation? <dev>       回读当前衰减
    """

    def __init__(self, host, port, device=1, timeout=3.0):
        self.io = ScpiSocket(host, port, timeout)
        self.device = device
        self.idn = self.io.query("*IDN?")

    def set_attenuation(self, db):
        self.io.write(f":OUTPut:ATTenuation {self.device},{db}")

    def get_attenuation(self):
        return self.io.query_float(f":OUTPut:ATTenuation? {self.device}")

    def set_attenuation_verified(self, db, settle=0.2):
        """设置并回读校验，偏差超过 0.5 dB 抛异常。"""
        self.set_attenuation(db)
        time.sleep(settle)
        actual = self.get_attenuation()
        if abs(actual - db) > 0.5:
            raise RuntimeError(f"VOA 设定 {db} dB 回读 {actual} dB，偏差过大")
        return actual

    def error(self):
        return self.io.error()

    def close(self):
        self.io.close()

    def __enter__(self):
        return self

    def __exit__(self, *exc):
        self.close()
