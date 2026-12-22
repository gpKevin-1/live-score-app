import { createRouter, createWebHistory } from 'vue-router'
import AdminView from '../views/AdminView.vue'
import BoardView from '../views/BoardView.vue'
import ManagerView from '../views/ManagerView.vue'
import RegistrationHomeView from '../views/RegistrationHomeView.vue'
import MatchDrawView from '../views/MatchDrawView.vue'
import QuickReportView from '../views/QuickReportView.vue'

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
            path: '/register',    // 報名首頁網址: http://localhost:5173/register
            name: 'register',
            component: RegistrationHomeView
        },
        {
            path: '/draw',        // 賽程分組與抽籤設定網址: http://localhost:5173/draw
            name: 'draw',
            component: MatchDrawView
        },
        {
            path: '/report',      // 裁判完賽快速回報網址: http://localhost:5173/report
            name: 'report',
            component: QuickReportView
        },
        {
            path: '/',            // 預設首頁可以直接導向管理者端
            redirect: '/manager'
        }
    ]
})

export default router