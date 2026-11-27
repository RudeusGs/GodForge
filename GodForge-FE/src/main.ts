import { createApp } from 'vue';
import { createPinia } from 'pinia';
import router from './router';
import { i18n } from './i18n';
import './style.css';
import 'bootstrap-icons/font/bootstrap-icons.css';
import App from './App.vue';

const app = createApp(App);

app.use(createPinia());
app.use(i18n);
app.use(router);

app.mount('#app');
