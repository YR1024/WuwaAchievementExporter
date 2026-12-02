using System.Buffers;
using System.Runtime.CompilerServices;

namespace WuwaAchievementFixture;

internal static class Program
{
    private static bool Version37;
    private static bool Version38;
    private static byte[] SyntheticResponse = [];

    [STAThread]
    private static void Main(string[] args)
    {
        Version37 = args.Contains("--3.7");
        Version38 = args.Contains("--3.8");
        SyntheticResponse = BuildResponse();
        ApplicationConfiguration.Initialize();
        using var form = new Form
        {
            Text = "鸣潮成就桥接本地验证窗口",
            Width = 640,
            Height = 240,
            StartPosition = FormStartPosition.CenterScreen
        };
        form.Controls.Add(new Label
        {
            AutoSize = false,
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleCenter,
            Font = new Font("Microsoft YaHei UI", 12),
            Text = $"本地合成样本已驻留内存\r\n4 组 / 24 条成就 / {SyntheticResponse.Length} 字节\r\n保持此窗口打开以验证 DLL Hook、管道和 JSON 导出"
        });
        using var timer = new System.Windows.Forms.Timer { Interval = 500 };
        timer.Tick += (_, _) => ExposeResponseParametersOnWindowStack();
        timer.Start();
        Application.Run(form);
        GC.KeepAlive(SyntheticResponse);
    }

    [MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.NoOptimization)]
    private static unsafe void ExposeResponseParametersOnWindowStack()
    {
        fixed (byte* payload = SyntheticResponse)
        {
            byte* parameters = stackalloc byte[24];
            *(int*)(parameters + 0) = 541;
            *(short*)(parameters + 4) = 103;
            *(ushort*)(parameters + 6) = Version38 ? (ushort)19753 : Version37 ? (ushort)26649 : (ushort)28221;
            *(byte**)(parameters + 8) = payload;
            *(ulong*)(parameters + 16) = (ulong)SyntheticResponse.Length;
            Thread.Sleep(80);
            GC.KeepAlive((nint)parameters);
        }
    }

    private static byte[] BuildResponse()
    {
        var writer = new ArrayBufferWriter<byte>();
        if (Version37 || Version38)
        {
            WriteVarintField(writer, Version38 ? 2u : 1u, 24);
            WriteVarintField(writer, Version38 ? 10u : 4u, 160);
        }
        for (int groupIndex = 0; groupIndex < 4; groupIndex++)
        {
            var group = new ArrayBufferWriter<byte>();
            var groupEntry = new ArrayBufferWriter<byte>();
            WriteVarintField(groupEntry, 1, (ulong)(1000 + groupIndex));
            WriteBytesField(group, 1, groupEntry.WrittenSpan);

            for (int entryIndex = 0; entryIndex < 6; entryIndex++)
            {
                var entry = new ArrayBufferWriter<byte>();
                WriteVarintField(entry, 1, (ulong)(100_000 + groupIndex * 100 + entryIndex));
                WriteVarintField(entry, 2, (ulong)(1_700_000_000 + entryIndex));
                WriteVarintField(entry, 3, 1);
                var progress = new ArrayBufferWriter<byte>();
                WriteVarintField(progress, 1, (ulong)(entryIndex + 1));
                WriteVarintField(progress, 2, 6);
                WriteBytesField(entry, 4, progress.WrittenSpan);
                WriteBytesField(group, 2, entry.WrittenSpan);
            }

            WriteBytesField(writer, Version38 ? 12u : Version37 ? 9u : 5u, group.WrittenSpan);
        }

        if (!Version37 && !Version38)
        {
            WriteVarintField(writer, 10, 160);
            WriteVarintField(writer, 13, 24);
        }
        return writer.WrittenSpan.ToArray();
    }

    private static void WriteBytesField(ArrayBufferWriter<byte> writer, uint field, ReadOnlySpan<byte> value)
    {
        WriteVarint(writer, ((ulong)field << 3) | 2);
        WriteVarint(writer, (ulong)value.Length);
        writer.Write(value);
    }

    private static void WriteVarintField(ArrayBufferWriter<byte> writer, uint field, ulong value)
    {
        WriteVarint(writer, (ulong)field << 3);
        WriteVarint(writer, value);
    }

    private static void WriteVarint(ArrayBufferWriter<byte> writer, ulong value)
    {
        Span<byte> buffer = stackalloc byte[10];
        int length = 0;
        while (value >= 0x80)
        {
            buffer[length++] = (byte)(value | 0x80);
            value >>= 7;
        }

        buffer[length++] = (byte)value;
        writer.Write(buffer[..length]);
    }
}
