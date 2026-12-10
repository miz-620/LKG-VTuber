import { defineConfig } from 'vite';

export default defineConfig({
  base: './',
  server: {
    host: 'localhost', // カメラ利用には localhost か https が必要
    port: 5173,
    open: true,
  },
  optimizeDeps: {
    exclude: ['@mediapipe/tasks-vision'],
  },
});
