document.addEventListener('DOMContentLoaded', function() {
    
    let currentPath = window.location.pathname.toLowerCase().replace(/\/$/, '');
    if (currentPath === '') currentPath = '/'; // Fallback for the home page
    
    const menuLinks = document.querySelectorAll('.sidebar a.menu-link');
    
    menuLinks.forEach(link => {
        
        let linkUrl = new URL(link.href);
        let linkPath = linkUrl.pathname.toLowerCase().replace(/\/$/, '');
        if (linkPath === '') linkPath = '/';
        
        // Remove the active class just in case of cached states
        link.classList.remove('active');

        if (currentPath === linkPath || 
            currentPath === linkPath + '/index' || 
            (linkPath !== '/' && currentPath.startsWith(linkPath + '/'))) {
            
            link.classList.add('active');
        }
    });
});