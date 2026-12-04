using System;
using System.Collections.Generic;
using System.Linq;
using Maimai.CrossPlatform.Core;

namespace AMDaemon
{
    public sealed class BackupRecord
    {
        public object Data { get; }
        public BackupDevice Device { get; }
        public BackupRecord(object data, BackupDevice device)
        {
            Data = data ?? throw new ArgumentNullException(nameof(data));
            Device = device;
        }
    }
    public static class Backup
    {
        private static BackupRecord[] records = Array.Empty<BackupRecord>();
        private static BackupRecordStatus[] status = Array.Empty<BackupRecordStatus>();
        public static bool IsAsync { get; set; }
        public static bool IsBusy => Core.Storage.IsBusy;
        private static string Key(int index) => "backup_record_" + index;
        public static bool SetupRecords(IEnumerable<BackupRecord> records)
        {
            if (!Core.IsReady || records == null) return false;
            var next = records.ToArray();
            if (Array.Exists(next, r => r == null)) return false;
            Backup.records = next;
            status = new BackupRecordStatus[next.Length];
            for (int i = 0; i < next.Length; i++)
            {
                status[i] = BackupRecordStatus.BrokenData;
                try
                {
                    if (!Core.Storage.TryRead(Key(i), out var data)) continue;
                    FieldSnapshot.Restore(next[i].Data, data);
                    status[i] = BackupRecordStatus.Valid;
                }
                catch (Exception e) { Core.ExceptionHook?.Invoke(new DaemonException(Key(i) + ": " + e.Message)); }
            }
            return true;
        }
        public static BackupRecordStatus GetRecordStatus(int recordIndex) => (uint)recordIndex < status.Length ? status[recordIndex] : BackupRecordStatus.InvalidCall;
        public static bool SaveRecord(int recordIndex)
        {
            if ((uint)recordIndex >= records.Length || !Core.IsReady) return false;
            try
            {
                Core.Storage.Write(Key(recordIndex), FieldSnapshot.Capture(records[recordIndex].Data));
                status[recordIndex] = BackupRecordStatus.Valid;
                return true;
            }
            catch (Exception e)
            {
                Core.ExceptionHook?.Invoke(new DaemonException(Key(recordIndex) + ": " + e.Message));
                return false;
            }
        }
    }
}
