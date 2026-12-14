import path from 'node:path';

// lint-staged pasa rutas absolutas, pero `dotnet format --include` solo acepta rutas relativas.
const relativa = (archivo) => `"${path.relative(import.meta.dirname, archivo)}"`;

export default {
	'*.cs': (archivos) => `dotnet format Logistica.slnx --include ${archivos.map(relativa).join(' ')}`,
};
