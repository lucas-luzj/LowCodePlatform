import { createApp } from 'vue';
import '../shared/design-tokens/tokens.css';
import App from './App.vue';
import { initRouter } from './router';

initRouter();
createApp(App).mount('#app');
