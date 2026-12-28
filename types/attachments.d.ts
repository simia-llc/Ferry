import type { Ferry, Attachments } from './core.js';
export type {
  Attachments,
  AttachmentCaptureReceipt,
  AttachmentFileStatus,
  AttachmentItem,
  AttachmentListOptions,
  AttachmentRecord,
  AttachmentRecordSummary,
  AttachmentStorage
} from './core.js';
export function createAttachments(options: { ferry: Ferry; address?: string }): Attachments;
