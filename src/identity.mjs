export function encodeIdentitySegment(identity) {
  if (typeof identity !== 'string' || !identity) throw new TypeError('Exact native identity required');
  return encodeURIComponent(identity).replace(/[!'()*]/g, char => `%${char.charCodeAt(0).toString(16).toUpperCase()}`);
}
export function decodeIdentitySegment(segment) {
  const value = decodeURIComponent(segment);
  if (encodeIdentitySegment(value) !== segment) throw new TypeError('Ambiguous native identity alias');
  return value;
}
