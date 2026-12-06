// The server's OpenAPI document, as the clients read it.
//
// Usage: node scripts/openapi-types.mjs <swagger.json from the server> <dir>
//
// Writes two files into <dir>: openapi.json, the document with its paths and
// schemas in a fixed order so that a build on another machine writes the same
// bytes, and schema.ts, one TypeScript type per schema in it. Both are
// committed; scripts/openapi.sh rebuilds them and fails when they differ.
//
// A generator of our own rather than a package: the usual one is built on the
// TypeScript 5 compiler API, the clients are on TypeScript 7, and what the
// server writes needs no more than the forty lines below to describe.
import { readFileSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';

const [source, target] = process.argv.slice(2);

if (!source || !target) {
  console.error('usage: node scripts/openapi-types.mjs <swagger.json> <dir>');
  process.exit(2);
}

const document = JSON.parse(readFileSync(source, 'utf8'));

const sorted = (object) =>
  Object.fromEntries(Object.entries(object ?? {}).sort(([a], [b]) => (a < b ? -1 : a > b ? 1 : 0)));

document.paths = sorted(document.paths);
document.components = { ...document.components, schemas: sorted(document.components?.schemas) };

writeFileSync(join(target, 'openapi.json'), `${JSON.stringify(document, null, 2)}\n`);

const schemas = document.components.schemas;

/** The schema a reference names, as the type of the same name. */
function referenced(ref) {
  const name = ref.replace('#/components/schemas/', '');

  if (!(name in schemas)) throw new Error(`${ref} names no schema in the document`);

  return name;
}

function type(schema, indent) {
  let written;

  if (schema.$ref) written = referenced(schema.$ref);
  else if (schema.allOf?.length === 1) written = type(schema.allOf[0], indent);
  else if (schema.enum) written = schema.enum.map((value) => JSON.stringify(value)).join(' | ');
  else if (schema.type === 'array') written = `${wrapped(type(schema.items ?? {}, indent))}[]`;
  else if (schema.type === 'object' || schema.properties) written = object(schema, indent);
  else if (schema.type === 'string') written = 'string';
  else if (schema.type === 'integer' || schema.type === 'number') written = 'number';
  else if (schema.type === 'boolean') written = 'boolean';
  else written = 'unknown';

  return schema.nullable ? `${written} | null` : written;
}

/** A union inside an array needs brackets: (string | null)[]. */
function wrapped(written) {
  return written.includes('|') ? `(${written})` : written;
}

function object(schema, indent) {
  const properties = Object.entries(schema.properties ?? {});
  const extra = schema.additionalProperties;

  if (properties.length === 0) {
    return extra && typeof extra === 'object' ? `Record<string, ${type(extra, indent)}>` : 'Record<string, never>';
  }

  // Every property is required: the server writes each one on every answer,
  // null included, so a field that may be absent is a field that is null.
  const inner = `${indent}  `;
  const lines = properties.map(([name, property]) => {
    const key = /^[A-Za-z_$][\w$]*$/.test(name) ? name : JSON.stringify(name);

    return `${inner}${key}: ${type(property, inner)};`;
  });

  return `{\n${lines.join('\n')}\n${indent}}`;
}

const out = [
  '// Generated from openapi.json by scripts/openapi.sh. Do not edit: change the',
  '// server and run the script. Each type is a schema of the document, written',
  '// as the server writes it: every property present, null where it may be.',
  '',
];

for (const [name, schema] of Object.entries(schemas)) {
  if (!/^[A-Za-z_$][\w$]*$/.test(name)) throw new Error(`${name} is not a name TypeScript can export`);

  out.push(`export type ${name} = ${type(schema, '')};`, '');
}

writeFileSync(join(target, 'schema.ts'), out.join('\n'));
