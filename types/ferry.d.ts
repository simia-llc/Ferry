import type { Ferry, FerryCall, BrowserClientDescriptor, BrowserTypesDescriptor } from './core.js';
export type * from './core.js';
export function createFerry(options: { call: FerryCall }): Ferry;
export function validateFerryClientTypes(pair: {
  runtimeDescriptor: BrowserClientDescriptor;
  typesDescriptor: BrowserTypesDescriptor;
  declarations: string;
}): { declarations: string; descriptor: BrowserTypesDescriptor };
