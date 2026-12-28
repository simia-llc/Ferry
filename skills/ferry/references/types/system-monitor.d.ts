import type { Ferry, SystemMonitor, SystemMonitorTask } from './core.js';
export type {
  SystemMonitor,
  SystemMonitorTask,
  SystemMonitorTaskState,
  SystemMonitorOutcome,
  SystemMonitorFailure,
  SystemMonitorLogEntry,
  SystemMonitorSchedule,
  SystemMonitorTaskOptions,
  SystemMonitorScope,
  SystemMonitorSubmission,
  SystemMonitorSubmissionReceipt,
  SystemMonitorReportOption,
  SystemMonitorReportFormat,
  Int64Input
} from './core.js';
export function createSystemMonitor(options: { ferry: Ferry; address?: string }): SystemMonitor;
export function isTaskActive(task: SystemMonitorTask | unknown): boolean;
