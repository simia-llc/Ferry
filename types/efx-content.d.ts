import type {
  Ferry,
  Efx,
  NativeRecord,
  NativeRow,
  EfxContentOptions,
  ContentReport,
  ContentSearchOptions,
  RelationshipOptions,
  SearchReport,
  RelationshipReport,
  Artifact,
  EfxSearchField
} from './core.js';
export function nativeField(value: NativeRecord, name: string): unknown;
export function acquireEfxContent(options: EfxContentOptions & { efx: Efx; ferry: Ferry }): Promise<ContentReport>;
export function describeEfxType(row: NativeRow): NativeRecord;
export function generateCallTemplates(content: ContentReport): NativeRecord;
export function generateReferenceMarkdown(content: ContentReport): Artifact;
export function decodeXml(bytes: Uint8Array): string;
export function searchEfxContent(
  content: ContentReport,
  options: ContentSearchOptions<EfxSearchField>
): Promise<SearchReport>;
export function sourceTokens(
  text: string
): { kind: 'identifier' | 'punctuation' | 'string' | 'character'; value: string; offset: number }[];
export function analyzeEfxRelationships(
  content: ContentReport,
  options?: RelationshipOptions
): Promise<RelationshipReport>;
