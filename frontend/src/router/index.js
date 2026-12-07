import { createRouter, createWebHistory } from 'vue-router'
import AdminView from '../views/AdminView.vue'
import BoardView from '../views/BoardView.vue'
import ManagerView from '../views/ManagerView.vue'

const router = createRouter({
  history: createWebHistory(import.meta.env.BASE_URL),
  routes: [
    {
      path: '/admin',       // 裁判端網址: http://localhost:5173/admin
      name: 'admin',
      component: AdminView
    },
    {
      path: '/board',       // 大會看板端網址: http://localhost:5173/board
      name: 'board',
      component: BoardView
    },
    {
      path: '/manager',     // 管理者網址: http://localhost:5173/manager
      name: 'manager',
      component: ManagerView
    },
    {
      path: '/',            // 預設首頁可以直接導向大會看板或裁判端
      redirect: '/board'
    }
  ]
})

export default router