window.hanysTheme = {
    initialize: function () {
        const savedTheme = localStorage.getItem("hanys-theme");
        const prefersDark = window.matchMedia("(prefers-color-scheme: dark)").matches;
        const isDark = savedTheme ? savedTheme === "dark" : prefersDark;
        document.documentElement.dataset.theme = isDark ? "dark" : "light";
        return isDark;
    },
    toggle: function () {
        const isDark = document.documentElement.dataset.theme !== "dark";
        document.documentElement.dataset.theme = isDark ? "dark" : "light";
        localStorage.setItem("hanys-theme", isDark ? "dark" : "light");
        return isDark;
    }
};
