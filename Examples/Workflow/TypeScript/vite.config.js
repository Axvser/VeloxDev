import { fileURLToPath, URL } from 'node:url';

export default {
  resolve: {
    alias: {
      '@veloxdev/core-webassembly': fileURLToPath(new URL('../../../Src/Core/VeloxDev.Core.WebAssembly/Scripts/veloxdev.webassembly.ts', import.meta.url)),
    },
  },
  server: {
    fs: { allow: [fileURLToPath(new URL('../../..', import.meta.url))] },
  },
};
