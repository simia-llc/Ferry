import type {
  Bpm,
  NativeRecord,
  BpmContentOptions,
  ContentReport,
  ContentSearchOptions,
  RelationshipOptions,
  SearchReport,
  RelationshipReport,
  Artifact,
  BpmSearchField
} from './core.js';
export function nativeField(value: NativeRecord, name: string): unknown;
export function acquireBpmContent(options: BpmContentOptions & { bpm: Bpm }): Promise<ContentReport>;
export function extractDirectiveCode(
  workflowJson: string | NativeRecord
): { nodeId: string | null; widget: string; path: string; code: string }[];
export function searchBpmContent(
  content: ContentReport,
  options: ContentSearchOptions<BpmSearchField>
): Promise<SearchReport>;
export function generateBpmReferenceMarkdown(content: ContentReport): Artifact;
export function analyzeBpmRelationships(
  content: ContentReport,
  options?: RelationshipOptions
): Promise<RelationshipReport>;
